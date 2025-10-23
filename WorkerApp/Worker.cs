using System.Globalization;
using System.Runtime.CompilerServices;
using Azure.Monitor.Ingestion;
using CsvHelper;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using WorkerApp.Api;
using WorkerApp.Options;

namespace WorkerApp;

public partial class Worker(
    LogsIngestionClient logsClient,
    IFileProvider fileProvider,
    IOptions<LogIngestionOptions> logOptions,
    ILogger<Worker> logger
) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            LoadSampleData();

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    // Grab five logs at once
                    var logs = Enumerable.Range(1, 5).SelectMany(_ => GetLogs());
                    
                    if (!logs.Any())
                    {
                        logDone();
                        break;
                    }

                    await UploadToLogsAsync(logOptions.Value.Stream, logs, stoppingToken);

                    logOk();
                }
                catch (Exception ex)
                {
                    logFail(ex);
                }
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
        catch (TaskCanceledException)
        {
            // Normal exit
        }
        catch (Exception ex)
        {
            logCritical(ex);
        }
    }

    private readonly List<CustomOneTrustMetadata> sampleData = new();
    private IEnumerator<CustomOneTrustMetadata>? sampleDataEnumerator = null;
    
    protected void LoadSampleData()
    {
        var directory = fileProvider.GetDirectoryContents("/");
        foreach (var file in directory.Where(f => f.Name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)))
        {
            DateTimeOffset parseOrNone(string? s)
            {
                return DateTimeOffset.TryParse(s, out var dto) ? dto : DateTimeOffset.MinValue;
            }

            using var stream = file.CreateReadStream();
            using var reader = new StreamReader(stream);

            // Load stream into sampleData from csv source
            using (var csv = new CsvReader(reader, CultureInfo.InvariantCulture))
            {
                var records = csv.GetRecords<object>();
                foreach (var record in records)
                {
                    var json = System.Text.Json.JsonSerializer.Serialize(record);
                    var dict = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, object>>(json);

                    try
                    {
                        var mrecord = new CustomOneTrustMetadata()
                        {
                            IngestionTime = parseOrNone(dict!["IngestionTime"]?.ToString()),
                            TimeGenerated = DateTimeOffset.UtcNow,
                            AssetID = dict["AssetID"]?.ToString(),
                            CreatedDateTime = parseOrNone(dict["CreatedDateTime"]?.ToString()),
                            AssetOwner = dict["AssetOwner"],
                            AssetName = dict["AssetName"]?.ToString(),
                            AssetType = dict["AssetType"]?.ToString(),
                            AssetPermissions = dict["AssetPermissions"],
                            AdditionalFields = dict["AdditionalFields"],
                            Provider = dict["Provider"]?.ToString(),
                            AssetSource = dict["AssetSource"]?.ToString(),
                            TenantID = dict["TenantID"]?.ToString(),
                            Workload = dict["Workload"]?.ToString(),
                            SubWorkload = dict["SubWorkload"]?.ToString(),
                            Location = dict["Location"]?.ToString(),
                            Region = parseOrNone(dict["Region"]?.ToString()),
                            Classification = dict["Classification"]?.ToString(),
                            ClassificationLastScanDateTime = parseOrNone(dict["ClassificationLastScanDateTime"]?.ToString()),
                            IsProtectedByDlp = dict.ContainsKey("IsProtectedByDlp") && bool.TryParse(dict["IsProtectedByDlp"]?.ToString(), out var isProtected) ? isProtected : false,
                            Risks = dict["Risks"]?.ToString(),
                            IdentityDirectorySource = dict["IdentityDirectorySource"]?.ToString(),
                            LastAccessDateTime = parseOrNone(dict["LastAccessDateTime"]?.ToString()),
                            LastModifiedDateTime = parseOrNone(dict["LastModifiedDateTime"]?.ToString()),
                            SensitivityLabel = dict["SensitivityLabel"]?.ToString(),
                            ThreatDetected = dict.ContainsKey("ThreatDetected") && bool.TryParse(dict["ThreatDetected"]?.ToString(), out var threatDetected) ? threatDetected : false,
                            ThreatCategory = dict["ThreatCategory"],
                            ThreatName = dict["ThreatName"],
                            RelatedIndicators = dict["RelatedIndicators"]?.ToString(),
                            RequestSourceIP = dict["RequestSourceIP"]?.ToString(),
                            RequestDestinationIP = dict["RequestDestinationIP"]?.ToString(),
                            AssetPath = dict["AssetPath"]?.ToString(),
                            InternalUserWithPermissionCount = dict["InternalUserWithPermissionCount"],
                            ExternalUserWithPermissionCount = dict["ExternalUserWithPermissionCount"],
                            DeviceName = dict["DeviceName"]?.ToString(),
                            UserName = dict["UserName"]?.ToString(),
                            AssetSize = dict["AssetSize"]?.ToString(),
                            MD5 = dict["MD5"]?.ToString(),
                            SHA1 = dict["SHA1"]?.ToString(),
                            SHA256 = dict["SHA256"]?.ToString(),
                            Extension = dict["Extension"]?.ToString(),
                            SignatureStatus = dict["SignatureStatus"]?.ToString(),
                            DomainName = dict["DomainName"]?.ToString(),
                            Subdomain = dict["Subdomain"]?.ToString(),
                            TopLevelDomain = dict["TopLevelDomain"]?.ToString(),
                            IPAddress = dict["IPAddress"]?.ToString(),
                            URL = dict["URL"]?.ToString(),
                            ISP = dict["ISP"]?.ToString(),
                            ASN = dict["ASN"]?.ToString()
                        };
                        sampleData.Add(mrecord);
                    }
                    catch (Exception ex)
                    {
                        logFail(ex);
                        continue;
                    }
                }
            }
        }

        if (sampleData.Any())
        {
            sampleDataEnumerator = sampleData.GetEnumerator();
        }
    }

    protected ICollection<CustomOneTrustMetadata> GenerateLogs()
    {
        var now = DateTimeOffset.UtcNow;
        var result = new List<CustomOneTrustMetadata>()
        {
            new()
            {
                IngestionTime = now,
                TimeGenerated = now,
                AssetSource = "Synthetic",
                AssetID = Guid.NewGuid().ToString(),
                AssetName = "Synthetic Asset",
                AssetType = "Server"
            }
        };

        return result;
    }


    protected ICollection<CustomOneTrustMetadata> GetLogs()
    {
        if (sampleDataEnumerator == null)
        {
            return GenerateLogs();
        }

        // All done? No more to send!
        if (!sampleDataEnumerator.MoveNext())
        {
            sampleDataEnumerator.Dispose();
            sampleDataEnumerator = null;
            return [];
        }

        return new List<CustomOneTrustMetadata> { sampleDataEnumerator.Current };
    }

    public async Task UploadToLogsAsync(string streamName, IEnumerable<object> dataPoints, CancellationToken stoppingToken)
    {
        try
        {
            var response = await logsClient.UploadAsync
            (
                ruleId: logOptions.Value.DcrImmutableId, 
                streamName: streamName,
                logs: dataPoints,
                cancellationToken: stoppingToken
            )
            .ConfigureAwait(false);

            switch (response?.IsError)
            {
                case null:
                    logSendNoResponse();
                    break;

                case true:
                    logSendFail(response.Status);
                    break;

                default:
                    logSentOk(streamName, dataPoints.Count(), response.Status);
                    break;
            }
        }
        catch (Exception ex)
        {
            logFail(ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "{Location}: OK", EventId = 1000)]
    public partial void logOk([CallerMemberName] string? location = null);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Location}: Failed", EventId = 1008)]
    public partial void logFail(Exception ex,[CallerMemberName] string? location = null);

    [LoggerMessage(Level = LogLevel.Critical, Message = "{Location}: Critical failure", EventId = 1009)]
    public partial void logCritical(Exception ex,[CallerMemberName] string? location = null);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Location}: Sent OK {Count} logs to {Stream} Status {Status}", EventId = 1100)]
    public partial void logSentOk(string Stream,int Count, int Status, [CallerMemberName] string? location = null);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Location}: Send failed, returned no response", EventId = 1107)]
    public partial void logSendNoResponse([CallerMemberName] string? location = null);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Location}: Send failed {Status}", EventId = 1108)]
    public partial void logSendFail(int Status, [CallerMemberName] string? location = null);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Location}: All logs sent, exiting", EventId = 1200)]
    public partial void logDone([CallerMemberName] string? location = null);
}

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using tsx_aggregator.models;
using tsx_aggregator.shared;

namespace tsx_aggregator;

internal partial class RawCollector : BackgroundService {

    /// <summary>
    /// This is one of the main functions of the Raw data collector.
    /// Fetches the current instrument directory from the TSX website.
    /// Creates new instruments and obsoletes instruments that are no longer listed.
    /// </summary>
    // Minimum fraction of currently-registered instruments that a fresh fetch must
    // contain before we trust it enough to obsolete the missing ones. Guards against
    // a partially-failed fetch (e.g., DNS blip mid-run) wiping the entire registry.
    private const double MinDirectoryRetentionRatio = 0.5;

    /// <summary>How long the directory may go without loading before a failed fetch is an error, not a warning.</summary>
    internal static readonly TimeSpan DirectoryStaleAfter = TimeSpan.FromDays(1);

    /// <summary>
    /// A failed directory fetch is retried an hour later and the registry keeps its instruments, so it is a warning;
    /// it is an error once the directory has not loaded for <see cref="DirectoryStaleAfter"/> (Next Steps 3.9).
    /// </summary>
    internal static LogLevel DirectoryFailureLevel(DateTime lastLoadedUtc, DateTime nowUtc) =>
        nowUtc - lastLoadedUtc >= DirectoryStaleAfter ? LogLevel.Error : LogLevel.Warning;

    private async Task ProcessFetchDirectory(CancellationToken ct) {
        _logger.LogInformation("ProcessFetchDirectory begin");

        // Map from company symbol --> instrument symbol --> InstrumentDto
        Dictionary<string, InstrumentDtoByInstrumentNameMap>? directory = await FetchInstrumentDirectory(ct);
        if (directory is null) {
            _logger.Log(DirectoryFailureLevel(_directoryLoadedUtc, DateTime.UtcNow),
                "ProcessFetchDirectory - aborting: directory fetch failed, skipping registry diff to avoid mass obsoletion. Last loaded {LastLoadedUtc:u}",
                _directoryLoadedUtc);
            return;
        }

        int fetchedInstrumentCount = 0;
        foreach (InstrumentDtoByInstrumentNameMap m in directory.Values)
            fetchedInstrumentCount += m.Count;

        int currentInstrumentCount = _registry.NumInstruments;
        if (currentInstrumentCount > 0
            && fetchedInstrumentCount < currentInstrumentCount * MinDirectoryRetentionRatio) {
            _logger.Log(DirectoryFailureLevel(_directoryLoadedUtc, DateTime.UtcNow),
                "ProcessFetchDirectory - aborting: fetched {Fetched} instruments vs {Current} currently registered (< {Ratio:P0}); refusing to obsolete. Last loaded {LastLoadedUtc:u}",
                fetchedInstrumentCount, currentInstrumentCount, MinDirectoryRetentionRatio, _directoryLoadedUtc);
            return;
        }
        _directoryLoadedUtc = DateTime.UtcNow;

        UpdateRegistryResults? instrumentUpdateResults = await UpdateRegistry(directory, ct);
        if (instrumentUpdateResults is null) {
            _logger.LogError("ProcessFetchDirectory - aborting: registry diff failed");
            return;
        }

        var newInstruments = instrumentUpdateResults.NewInstruments;
        var revivedInstruments = instrumentUpdateResults.RevivedInstruments;
        var obsoletedInstruments = instrumentUpdateResults.ObsoletedInstruments;

        _logger.LogInformation("ProcessFetchDirectory - new:{NumNewInstruments},revived:{NumRevivedInstruments},obsolete:{NumObsoletedInstruments}",
            newInstruments.Count, revivedInstruments.Count, obsoletedInstruments.Count);

        if (instrumentUpdateResults.IsEmpty) {
            _logger.LogInformation("ProcessFetchDirectory - no new, revived or obsoleted instruments");
            return;
        }

        IReadOnlyList<InstrumentDto> newInstruments_ = (IReadOnlyList<InstrumentDto>)newInstruments;
        IReadOnlyList<InstrumentDto> revivedInstruments_ = (IReadOnlyList<InstrumentDto>)revivedInstruments;
        IReadOnlyList<InstrumentDto> obsoletedInstruments_ = (IReadOnlyList<InstrumentDto>)obsoletedInstruments;
        Result res = await _dbm.UpdateInstrumentList(newInstruments_, revivedInstruments_, obsoletedInstruments_, ct);

        if (!res.Success) {
            _logger.LogInformation("ProcessFetchDirectory - end. Success: {Success}. Error: {Error}", res.Success, res.ErrMsg);
            RestoreDbAndRegistryConsistency(instrumentUpdateResults);
            return;
        }

        // Signal that the directory is available for downstream services (e.g. QuoteService)
        _ = _registry.DirectoryInitialized.TrySetResult();

        _logger.LogInformation("ProcessFetchDirectory - end. Success: {Success}", res.Success);
    }

    internal async Task<UpdateRegistryResults?> UpdateRegistry(
        Dictionary<string, InstrumentDtoByInstrumentNameMap> directory,
        CancellationToken ct) {
        // The registry only holds active instruments, so anything that was obsoleted looks
        // brand new here. Those instruments still own their natural key in the database, so
        // they have to be updated in place rather than inserted.
        (Result idsRes, IReadOnlyDictionary<InstrumentKey, long> obsoletedInstrumentIds) = await _dbm.GetObsoletedInstrumentIds(ct);
        if (!idsRes.Success) {
            _logger.LogError("UpdateRegistry - could not load obsoleted instrument ids: {Error}", idsRes.ErrMsg);
            return null;
        }

        IList<InstrumentDto> candidateInstrumentList = _registry.GetNewInstruments(directory);
        var newInstrumentList = new List<InstrumentDto>();
        var revivedInstrumentList = new List<InstrumentDto>();

        foreach (InstrumentDto candidate in candidateInstrumentList) {
            // InstrumentDto derives from InstrumentKey, but record equality is type-sensitive,
            // so the key has to be rebuilt to match the dictionary's key type.
            var candidateKey = new InstrumentKey(candidate.CompanySymbol, candidate.InstrumentSymbol, candidate.Exchange);
            if (obsoletedInstrumentIds.TryGetValue(candidateKey, out long existingInstrumentId)) {
                InstrumentDto revived = candidate with { InstrumentId = existingInstrumentId };
                revivedInstrumentList.Add(revived);
                _registry.AddInstrument(revived);
                _logger.LogInformation("UpdateRegistry - re-listing previously obsoleted instrument: {CompanySymbol},{InstrumentSymbol},id:{InstrumentId}",
                    revived.CompanySymbol, revived.InstrumentSymbol, existingInstrumentId);
                continue;
            }

            InstrumentDto added = candidate with { InstrumentId = (long)await _dbm.GetNextId64(ct) };
            newInstrumentList.Add(added);
            _registry.AddInstrument(added);
        }

        IList<InstrumentDto> obsoletedInstrumentList = _registry.GetObsoletedInstruments(directory);
        foreach (var obsoletedInstrument in obsoletedInstrumentList)
            _registry.RemoveInstrument(obsoletedInstrument);

        return new UpdateRegistryResults(newInstrumentList, revivedInstrumentList, obsoletedInstrumentList);
    }

    /// <summary>
    /// Fixes the registry when it has gone out of sync with the database
    /// Used if registry update succeeded, but database update failed
    /// </summary>
    private void RestoreDbAndRegistryConsistency(UpdateRegistryResults instrumentUpdateResults) {
        // Database and registry are not consistent with each other now

        // Add back in the obsoleted elements
        foreach (var obsoletedInstrument in instrumentUpdateResults.ObsoletedInstruments)
            _registry.AddInstrument(obsoletedInstrument);

        // Remove the newly inserted elements
        foreach (var newInstrument in instrumentUpdateResults.NewInstruments)
            _registry.RemoveInstrument(newInstrument);

        // Remove the re-listed elements; they are still obsoleted in the database
        foreach (var revivedInstrument in instrumentUpdateResults.RevivedInstruments)
            _registry.RemoveInstrument(revivedInstrument);

        // Database and registry are back in consistent state
    }

    private async Task<Dictionary<string, InstrumentDtoByInstrumentNameMap>?> FetchInstrumentDirectory(CancellationToken ct) {
        var directory = new Dictionary<string, InstrumentDtoByInstrumentNameMap>();
        string[] letters = {
            "A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L", "M", "N", "O", "P", "Q", "R", "S", "T", "U", "V", "W", "X", "Y", "Z", "0-9"
        };

        try {
            foreach (string curLetter in letters) {
                using HttpRequestMessage request = CreateFetchDirectoryHttpRequest(curLetter);

                _logger.LogInformation("FetchInstrumentDirectory - fetching letter:{Letter}", curLetter);

                using HttpResponseMessage response = await _httpClient.SendAsync(request, ct).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) {
                    // Skipping the letter would hand back a directory that looks complete but is
                    // missing a whole slice of the alphabet, and the caller would obsolete every
                    // instrument in it. Fail the entire fetch instead.
                    _logger.LogWarning("FetchInstrumentDirectory - letter:{Letter}, HTTP request failed with status code: {StatusCode}. Abandoning fetch",
                        curLetter, response.StatusCode);
                    return null;
                }

                string json = await response.Content.ReadAsStringAsync(ct);
                using JsonDocument doc = JsonDocument.Parse(json);
                JsonElement root = doc.RootElement;
                JsonElement curLetterDirectory = GetDirectoryForLetter(root, curLetter);
                if (curLetterDirectory.ValueKind == JsonValueKind.Undefined) {
                    _logger.LogWarning("FetchInstrumentDirectory - letter:{Letter}, no usable directory in response. Abandoning fetch", curLetter);
                    return null;
                }

                foreach (JsonElement company in curLetterDirectory.EnumerateArray()) {
                    var (companySymbol, companyName, instruments) = ExtractCompanyDetails(company, curLetter);
                    if (companySymbol is null || companyName is null || instruments.ValueKind is JsonValueKind.Undefined)
                        continue;

                    foreach (JsonElement instrument in instruments.EnumerateArray()) {
                        var (instrumentSymbol, instrumentName) = ExtractInstrumentDetails(instrument, curLetter);
                        if (instrumentSymbol is null || instrumentName is null)
                            continue;

                        var dto = new InstrumentDto(
                            0,
                            Constants.TsxExchange,
                            companySymbol,
                            companyName,
                            instrumentSymbol,
                            instrumentName,
                            DateTimeOffset.UtcNow,
                            null);

                        if (!ShouldAddInstrument(dto))
                            continue;

                        _ = directory.TryGetValue(dto.CompanySymbol, out InstrumentDtoByInstrumentNameMap? instrumentMap);
                        if (instrumentMap is null) {
                            _logger.LogInformation("Adding new company symbol to directory: {CompanySymbol}", dto.CompanySymbol);
                            directory[dto.CompanySymbol] = instrumentMap = new InstrumentDtoByInstrumentNameMap();
                        }

                        _ = instrumentMap.TryGetValue(dto.InstrumentSymbol, out InstrumentDto? instrumentFromMap);
                        if (instrumentFromMap is null) {
                            _logger.LogInformation("Adding new instrument symbol to directory: {CompanySymbol},{InstrumentSymbol}",
                                dto.CompanySymbol, dto.InstrumentSymbol);
                            instrumentMap[dto.InstrumentSymbol] = instrumentFromMap = dto;
                        }
                        else {
                            _logger.LogInformation("Instrument already exists in directory, not adding: {Instrument}", dto);
                        }
                    }
                }
            }
        } catch (Exception ex) {
            _logger.LogWarning(ex, "FetchInstrumentDirectory error");
            return null;
        }

        return directory;
    }

    private static HttpClient CreateFetchDirectoryHttpClient(IHttpClientFactory _) {
        var handler = new SocketsHttpHandler {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
            ConnectCallback = async (context, cancellationToken) => {
                // Force IPv4 — TSX's IPv6 endpoints are unreachable
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                await socket.ConnectAsync(context.DnsEndPoint.Host, context.DnsEndPoint.Port, cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            }
        };
        var httpClient = new HttpClient(handler);
        httpClient.Timeout = TimeSpan.FromSeconds(30);
        httpClient.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
        httpClient.DefaultRequestHeaders.Add("Accept", "application/json, text/javascript, */*; q=0.01");
        httpClient.DefaultRequestHeaders.Add("Accept-Language", "en-US,en;q=0.9");
        httpClient.DefaultRequestHeaders.Add("cookie", "tmx_locale=en;");
        return httpClient;
    }

    private static HttpRequestMessage CreateFetchDirectoryHttpRequest(string curLetter) {
        var request = new HttpRequestMessage {
            RequestUri = new Uri($"https://www.tsx.com/json/company-directory/search/tsx/{curLetter}"),
            Method = HttpMethod.Get,
            Headers = {
                        { "Referer", "https://www.tsx.com/listings/listing-with-us/listed-company-directory?lang=en" }
                    },
            Content = null
        };
        return request;
    }

    private JsonElement GetDirectoryForLetter(JsonElement root, string curLetter) {
        if (!root.TryGetProperty("results", out JsonElement curLetterDirectory)) {
            _logger.LogWarning("FetchInstrumentDirectory - letter:{Letter} - 'results' property not found", curLetter);
            return default;
        }
        if (curLetterDirectory.ValueKind != JsonValueKind.Array) {
            _logger.LogWarning("FetchInstrumentDirectory - letter:{Letter} - directory is not in array form", curLetter);
            return default;
        }

        return curLetterDirectory;
    }

    private (string?, string?, JsonElement) ExtractCompanyDetails(JsonElement company, string curLetter) {
        if (!company.TryGetProperty("symbol", out JsonElement companySymbol)) {
            _logger.LogWarning("FetchInstrumentDirectory - letter:{Letter},company:{@company} - no 'symbol' property", curLetter, company);
            return (null, null, default);
        }
        if (!company.TryGetProperty("name", out JsonElement companyName)) {
            _logger.LogWarning("FetchInstrumentDirectory - letter:{Letter},company:{@company} - no 'name' property", curLetter, company);
            return (null, null, default);
        }
        if (!company.TryGetProperty("instruments", out JsonElement instruments)
            || instruments.ValueKind != JsonValueKind.Array) {
            _logger.LogWarning("FetchInstrumentDirectory - letter:{Letter},company:{@company} - no 'instruments' property, or not an array", curLetter, company);
            return (null, null, default);
        }

        return (companySymbol.GetString(), companyName.GetString(), instruments);
    }

    private (string?, string?) ExtractInstrumentDetails(JsonElement instrument, string curLetter) {
        if (!instrument.TryGetProperty("symbol", out JsonElement instrumentSymbol)) {
            _logger.LogWarning("FetchInstrumentDirectory - letter:{Letter},instrument:{@instrument} - no 'symbol' property", curLetter, instrument);
            return (null, null);
        }
        if (!instrument.TryGetProperty("name", out JsonElement instrumentName)) {
            _logger.LogWarning("FetchInstrumentDirectory - letter:{Letter},instrument:{@instrument} - no 'name' property", curLetter, instrument);
            return (null, null);
        }

        return (instrumentSymbol.GetString(), instrumentName.GetString());
    }

    private bool ShouldAddInstrument(InstrumentDto dto) {
        if (dto.IsTsxPreferredShares) {
            _logger.LogInformation("Instrument preferred shared, not adding: {Instrument}", dto);
            return false;
        }
        if (dto.IsTsxWarrant) {
            _logger.LogInformation("Instrument is a warrant, not adding: {Instrument}", dto);
            return false;
        }
        if (dto.IsTsxCompanyBonds) {
            _logger.LogInformation("Instrument is company bonds, not adding: {Instrument}", dto);
            return false;
        }
        if (dto.IsTsxETF) {
            _logger.LogInformation("Instrument is an ETF, not adding: {Instrument}", dto);
            return false;
        }
        if (dto.IsTsxBmoMutualFund) {
            _logger.LogInformation("Instrument is a BMO Mutual fund, not adding: {Instrument}", dto);
            return false;
        }
        if (dto.IsPimcoMutualFund) {
            _logger.LogInformation("Instrument is a PIMCO Mutual fund, not adding: {Instrument}", dto);
            return false;
        }
        if (dto.IsTsxMutualFund) {
            _logger.LogInformation("Instrument is a Mutual fund, not adding: {Instrument}", dto);
            return false;
        }
        if (dto.IsTsxCdr) {
            _logger.LogInformation("Instrument is a CDR (CAD Hedged), not adding: {Instrument}", dto);
            return false;
        }
        if (dto.IsTsxPrivatePool) {
            _logger.LogInformation("Instrument is a Private Pool, not adding: {Instrument}", dto);
            return false;
        }
        if (dto.IsTsxFidelityPortfolio) {
            _logger.LogInformation("Instrument is a Fidelity Portfolio, not adding: {Instrument}", dto);
            return false;
        }

        return true;
    }
}

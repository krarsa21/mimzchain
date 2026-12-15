using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MimzChainWeb.Bridge;

/// <summary>One log entry as returned by eth_getLogs.</summary>
public sealed class RawLog
{
    [JsonPropertyName("transactionHash")] public string TransactionHash { get; set; } = "";
    [JsonPropertyName("logIndex")] public string LogIndex { get; set; } = "0x0";
    [JsonPropertyName("blockNumber")] public string BlockNumber { get; set; } = "0x0";
    [JsonPropertyName("blockHash")] public string BlockHash { get; set; } = "";
    [JsonPropertyName("topics")] public string[] Topics { get; set; } = [];
    [JsonPropertyName("data")] public string Data { get; set; } = "0x";
    [JsonPropertyName("removed")] public bool Removed { get; set; }
}

/// <summary>Minimal JSON-RPC client for an EVM node. Only the calls the deposit watcher needs.</summary>
public sealed class EvmRpc(HttpClient http, BridgeOptions options)
{
    /// <summary>keccak256("Transfer(address,address,uint256)") — ERC-20 Transfer event topic.</summary>
    public const string TransferTopic = "0xddf252ad1be2c89b69c2b068fc378daa952ba7f163c4a11628f55a4df523b3ef";

    private int _nextId;

    public async Task<long> GetChainIdAsync(CancellationToken ct) =>
        ParseHex(await CallAsync<string>("eth_chainId", [], ct));

    public async Task<long> GetBlockNumberAsync(CancellationToken ct) =>
        ParseHex(await CallAsync<string>("eth_blockNumber", [], ct));

    /// <summary>Transfer logs of the configured token whose recipient (topic 2) is one of toTopics, inclusive block range.</summary>
    public Task<List<RawLog>> GetTransferLogsAsync(long fromBlock, long toBlock, IReadOnlyList<string> toTopics, CancellationToken ct)
    {
        var filter = new
        {
            fromBlock = "0x" + fromBlock.ToString("x", CultureInfo.InvariantCulture),
            toBlock = "0x" + toBlock.ToString("x", CultureInfo.InvariantCulture),
            address = options.TokenContract,
            topics = new object?[] { TransferTopic, null, toTopics },
        };
        return CallAsync<List<RawLog>>("eth_getLogs", [filter], ct);
    }

    public static long ParseHex(string hex)
    {
        if (!hex.StartsWith("0x", StringComparison.Ordinal))
            throw new FormatException("RPC returned a value without 0x prefix.");
        return long.Parse(hex[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    }

    private async Task<T> CallAsync<T>(string method, object[] parameters, CancellationToken ct)
    {
        var request = new
        {
            jsonrpc = "2.0",
            id = Interlocked.Increment(ref _nextId),
            method,
            @params = parameters,
        };

        using HttpResponseMessage response = await http.PostAsJsonAsync(options.RpcUrl, request, ct);
        response.EnsureSuccessStatusCode();

        using JsonDocument doc = await JsonDocument.ParseAsync(
            await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        JsonElement root = doc.RootElement;

        if (root.TryGetProperty("error", out JsonElement error))
            throw new InvalidOperationException($"RPC {method} failed: {error.GetRawText()}");

        return root.GetProperty("result").Deserialize<T>()
            ?? throw new InvalidOperationException($"RPC {method} returned no result.");
    }
}

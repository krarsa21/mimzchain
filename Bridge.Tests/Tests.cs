using System.Net;
using System.Numerics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using MimzChainWeb.Bridge;

namespace BridgeTests;

/// <summary>A tiny fake EVM node. Logs live in blocks; tests move the head and can replace history (reorg).</summary>
sealed class FakeNode : HttpMessageHandler
{
    public long Head; public long ChainId = 97; public long MalformedBlock = -1;
    public List<(long block, string hash, string tx, int idx, string to, BigInteger amount, bool removed, string token)> Logs = new();
    public List<(long from, long to, int topicCount)> GetLogsCalls = new();
    public string TokenAddress = "0x" + new string('7', 40);

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(req.Content!.ReadAsStringAsync(ct).Result);
        var root = doc.RootElement; string method = root.GetProperty("method").GetString()!; object? result;
        switch (method)
        {
            case "eth_chainId": result = "0x" + ChainId.ToString("x"); break;
            case "eth_blockNumber": result = "0x" + Head.ToString("x"); break;
            case "eth_getLogs":
                var f = root.GetProperty("params")[0];
                long from = Convert.ToInt64(f.GetProperty("fromBlock").GetString()![2..], 16);
                long to = Convert.ToInt64(f.GetProperty("toBlock").GetString()![2..], 16);
                var topics = f.GetProperty("topics")[2].EnumerateArray().Select(e => e.GetString()!).ToHashSet();
                GetLogsCalls.Add((from, to, topics.Count));
                string token = f.GetProperty("address").GetString()!;
                result = Logs.Where(l => l.block >= from && l.block <= to && l.token == token
                                         && topics.Contains("0x" + new string('0', 24) + l.to[2..]))
                    .Select(l => new {
                        transactionHash = l.tx, logIndex = "0x" + l.idx.ToString("x"), blockNumber = "0x" + l.block.ToString("x"),
                        blockHash = l.hash,
                        topics = new[] { RpcTopic, "0x" + new string('0', 24) + new string('1', 40), "0x" + new string('0', 24) + l.to[2..] },
                        data = l.block == MalformedBlock ? "0x1234" : "0x" + l.amount.ToString("x").TrimStart('0').PadLeft(64, '0'), removed = l.removed }).ToList();
                break;
            default: throw new InvalidOperationException(method);
        }
        string json = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, result });
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
    }
    public const string RpcTopic = EvmRpc.TransferTopic;
}

sealed class MemStore : IDepositStore
{
    public Dictionary<string, long> Cursors = new();
    public List<string> Watched = new();
    public List<(string chain, string tx, int idx, long block, string blockHash, string to, string amount, string status)> Rows = new();
    public Task EnsureSchemaAsync(CancellationToken ct) => Task.CompletedTask;
    public Task<List<string>> GetWatchedAddressesAsync(string chain, CancellationToken ct) => Task.FromResult(Watched.ToList());
    public Task<long?> GetCursorAsync(string chain, CancellationToken ct) => Task.FromResult(Cursors.TryGetValue(chain, out var v) ? (long?)v : null);
    public Task SetCursorAsync(string chain, long last, CancellationToken ct) { Cursors[chain] = Math.Max(Cursors.GetValueOrDefault(chain, long.MinValue), last); return Task.CompletedTask; }
    public Task<bool> InsertConfirmedAsync(string chain, string tx, int idx, long block, string blockHash, string token, string to, string amount, CancellationToken ct)
    {
        if (Rows.Any(r => r.chain == chain && r.tx == tx && r.idx == idx)) return Task.FromResult(false);
        Rows.Add((chain, tx, idx, block, blockHash, to, amount, "confirmed")); return Task.FromResult(true);
    }
}

static class T
{
    public static int Failed;
    public static void Ok(bool c, string m) { if (!c) { Failed++; Console.WriteLine("  FAIL: " + m); } else Console.WriteLine("  ok  : " + m); }
}

public static class Program
{
    const string Dep = "0x1111111111111111111111111111111111111111";
    const string Dep2 = "0x2222222222222222222222222222222222222222";
    static string H(char c) => "0x" + new string(c, 64);

    static (DepositWatcher w, FakeNode n, MemStore s) Make(int confirmations = 5, long start = 100, int watchedCount = 1)
    {
        var node = new FakeNode();
        var opts = new BridgeOptions { RpcUrl = "http://fake", TokenContract = node.TokenAddress, ChainId = 97, Confirmations = confirmations, StartBlock = start, ConnectionString = "x" };
        var store = new MemStore(); store.Watched.Add(Dep);
        for (int i = 1; i < watchedCount; i++) store.Watched.Add("0x" + i.ToString("x40"));
        var rpc = new EvmRpc(new HttpClient(node), opts);
        return (new DepositWatcher(opts, rpc, store, NullLogger<DepositWatcher>.Instance), node, store);
    }

    public static async Task<int> Main()
    {
        var ct = CancellationToken.None;

        Console.WriteLine("1. A deposit is recorded only once it has the required confirmations");
        { var (w, n, s) = Make(confirmations: 5);
          n.Logs.Add((100, H('a'), H('1'), 0, Dep, new BigInteger(5) * BigInteger.Pow(10, 18), false, n.TokenAddress));
          n.Head = 102; await w.ScanOnceAsync(ct);
          T.Ok(s.Rows.Count == 0, "head 102 (2 confirmations): nothing recorded yet");
          n.Head = 105; await w.ScanOnceAsync(ct);
          T.Ok(s.Rows.Count == 1 && s.Rows[0].status == "confirmed", "head 105: recorded as confirmed");
          T.Ok(s.Rows[0].amount == "5000000000000000000", "amount is the exact 18-decimals integer");
          T.Ok(s.Rows[0].blockHash == H('a'), "block hash is stored for later re-verification"); }

        Console.WriteLine("2. A reorg inside the confirmation window never produces a deposit (the old code kept it as 'pending' then 'confirmed')");
        { var (w, n, s) = Make(confirmations: 5);
          n.Logs.Add((100, H('a'), H('1'), 0, Dep, 1000, false, n.TokenAddress));
          n.Head = 103; await w.ScanOnceAsync(ct);            // deposit visible but only 3 deep
          n.Logs.Clear();                                       // chain reorganises: the transfer is gone
          n.Logs.Add((101, H('b'), H('2'), 0, "0x" + new string('9', 40), 7, false, n.TokenAddress));
          n.Head = 120; await w.ScanOnceAsync(ct);
          T.Ok(s.Rows.Count == 0, "orphaned deposit was never recorded, so it can never be minted"); }

        Console.WriteLine("3. Re-scanning is idempotent and the cursor never moves backwards");
        { var (w, n, s) = Make(confirmations: 2);
          n.Logs.Add((100, H('a'), H('1'), 0, Dep, 1000, false, n.TokenAddress));
          n.Head = 110; await w.ScanOnceAsync(ct); long c1 = s.Cursors[BridgeOptions.ChainKey];
          s.Cursors[BridgeOptions.ChainKey] = 99;               // simulate a stale writer
          await w.ScanOnceAsync(ct);
          T.Ok(s.Rows.Count == 1, "the same transfer is still stored once");
          T.Ok(c1 == 108 && s.Cursors[BridgeOptions.ChainKey] == 108, "cursor ends at head - confirmations (108)"); }

        Console.WriteLine("4. Start block is respected, and unwatched / removed logs are ignored");
        { var (w, n, s) = Make(confirmations: 1, start: 100);
          n.Logs.Add((90, H('a'), H('1'), 0, Dep, 1, false, n.TokenAddress));      // before start block
          n.Logs.Add((101, H('b'), H('2'), 0, Dep2, 1, false, n.TokenAddress));    // not a watched address
          n.Logs.Add((102, H('c'), H('3'), 0, Dep, 1, true, n.TokenAddress));      // removed=true
          n.Logs.Add((103, H('d'), H('4'), 0, Dep, 1, false, "0x" + new string('8', 40))); // some other token
          n.Head = 110; await w.ScanOnceAsync(ct);
          T.Ok(s.Rows.Count == 0, "none of those four are recorded");
          T.Ok(n.GetLogsCalls.Min(c => c.from) == 100, "never asked the node about blocks before the start block"); }

        Console.WriteLine("5. Many watched addresses are queried in batches, and big ranges in chunks");
        { var (w, n, s) = Make(confirmations: 1, start: 100, watchedCount: 250);
          n.Head = 1300; await w.ScanOnceAsync(ct);
          T.Ok(n.GetLogsCalls.Max(c => c.topicCount) <= DepositWatcher.MaxTopicsPerQuery, $"no query carried more than {DepositWatcher.MaxTopicsPerQuery} addresses");
          T.Ok(n.GetLogsCalls.Max(c => c.to - c.from + 1) <= DepositWatcher.ChunkBlocks, $"no query spanned more than {DepositWatcher.ChunkBlocks} blocks");
          T.Ok(s.Cursors[BridgeOptions.ChainKey] == 1299, "cursor reached head - confirmations"); }

        Console.WriteLine("6. Largest possible uint256 amount survives; a malformed log stops the scan without moving the cursor");
        { var (w, n, s) = Make(confirmations: 1);
          n.Logs.Add((100, H('a'), H('1'), 0, Dep, BigInteger.Pow(2, 256) - 1, false, n.TokenAddress));
          n.Head = 110; await w.ScanOnceAsync(ct);
          T.Ok(s.Rows.Count == 1 && s.Rows[0].amount.Length == 78, "2^256-1 stored as an exact 78-digit number (fits NUMERIC(78,0))"); }

        { var (w, n, s) = Make(confirmations: 1);
          n.Logs.Add((100, H('a'), H('1'), 0, Dep, 1, false, n.TokenAddress));
          n.Logs.Add((101, H('b'), H('2'), 0, Dep, 1, false, n.TokenAddress));
          n.MalformedBlock = 101;                              // the node returns a truncated `data` field for block 101
          n.Head = 110;
          bool threw = false; try { await w.ScanOnceAsync(ct); } catch (FormatException) { threw = true; }
          T.Ok(threw, "malformed log makes the scan fail loudly");
          T.Ok(!s.Cursors.ContainsKey(BridgeOptions.ChainKey), "cursor was not advanced past the bad chunk (the error stays visible and is retried)"); }

        Console.WriteLine(T.Failed == 0 ? "\nALL BRIDGE CHECKS PASSED" : $"\n{T.Failed} FAILURE(S)");
        return T.Failed;
    }
}

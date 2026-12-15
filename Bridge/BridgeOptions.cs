using System.Globalization;

namespace MimzChainWeb.Bridge;

/// <summary>
/// Settings for the BNB testnet deposit watcher (bridge phase 2).
/// Read from environment. Disabled unless MIMZ_BRIDGE_ENABLED=1.
/// When enabled, every value is required and invalid values stop startup (fail closed).
/// </summary>
public sealed class BridgeOptions
{
    public const string ChainKey = "bnb-testnet";

    public required string RpcUrl { get; init; }
    public required string TokenContract { get; init; }
    public required long ChainId { get; init; }
    public required int Confirmations { get; init; }
    public required long StartBlock { get; init; }
    public required string ConnectionString { get; init; }

    public static BridgeOptions? FromEnvironment()
    {
        if (Environment.GetEnvironmentVariable("MIMZ_BRIDGE_ENABLED") != "1")
            return null;

        string token = Required("MIMZ_BRIDGE_BNB_TOKEN").ToLowerInvariant();
        if (!IsHexAddress(token))
            throw new InvalidOperationException("MIMZ_BRIDGE_BNB_TOKEN must be a 0x address with 40 hex digits.");

        long chainId = RequiredNumber("MIMZ_BRIDGE_BNB_CHAIN_ID", 1, long.MaxValue);
        int confirmations = (int)RequiredNumber("MIMZ_BRIDGE_BNB_CONFIRMATIONS", 1, 10_000);
        long startBlock = RequiredNumber("MIMZ_BRIDGE_BNB_START_BLOCK", 0, long.MaxValue);

        return new BridgeOptions
        {
            RpcUrl = Required("MIMZ_BRIDGE_BNB_RPC"),
            TokenContract = token,
            ChainId = chainId,
            Confirmations = confirmations,
            StartBlock = startBlock,
            ConnectionString = Required("MIMZ_PG_CONNECTION"),
        };
    }

    public static bool IsHexAddress(string value) =>
        value.Length == 42 && value.StartsWith("0x", StringComparison.Ordinal) && value.Skip(2).All(Uri.IsHexDigit);

    private static string Required(string name)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"{name} is required when MIMZ_BRIDGE_ENABLED=1.");
        return value.Trim();
    }

    private static long RequiredNumber(string name, long min, long max)
    {
        string raw = Required(name);
        if (!long.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out long value) || value < min || value > max)
            throw new InvalidOperationException($"{name} must be an integer between {min} and {max}.");
        return value;
    }
}

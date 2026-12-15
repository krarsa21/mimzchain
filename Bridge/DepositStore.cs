using Npgsql;

namespace MimzChainWeb.Bridge;

/// <summary>What the watcher needs from storage. Lets the scan logic be tested without a database.</summary>
public interface IDepositStore
{
    Task EnsureSchemaAsync(CancellationToken ct);
    Task<List<string>> GetWatchedAddressesAsync(string chain, CancellationToken ct);
    Task<long?> GetCursorAsync(string chain, CancellationToken ct);
    Task SetCursorAsync(string chain, long lastBlock, CancellationToken ct);
    Task<bool> InsertConfirmedAsync(
        string chain, string txHash, int logIndex, long blockNumber, string blockHash, string token, string toAddress, string amount, CancellationToken ct);
}

/// <summary>
/// Postgres storage for bridge deposits. A deposit is stored only once it already has the required
/// confirmations, so every row starts as 'confirmed' (phase 3 moves it on to minted).
/// UNIQUE(chain, tx_hash, log_index) makes re-scanning a block range harmless.
/// </summary>
public sealed class DepositStore(BridgeOptions options) : IDepositStore, IAsyncDisposable
{
    private const string SchemaSql = """
        CREATE TABLE IF NOT EXISTS bridge_cursor (
            chain       TEXT PRIMARY KEY,
            last_block  BIGINT NOT NULL
        );
        CREATE TABLE IF NOT EXISTS bridge_watch_addresses (
            chain    TEXT NOT NULL,
            address  TEXT NOT NULL,
            owner    TEXT NOT NULL,
            PRIMARY KEY (chain, address)
        );
        CREATE TABLE IF NOT EXISTS bridge_deposits (
            id           BIGSERIAL PRIMARY KEY,
            chain        TEXT NOT NULL,
            tx_hash      TEXT NOT NULL,
            log_index    INT NOT NULL,
            block_number BIGINT NOT NULL,
            block_hash   TEXT,
            token        TEXT NOT NULL,
            to_address   TEXT NOT NULL,
            amount       NUMERIC(78,0) NOT NULL,
            status       TEXT NOT NULL CHECK (status IN ('pending', 'confirmed', 'minted', 'failed')),
            created_at   TIMESTAMPTZ NOT NULL DEFAULT now(),
            updated_at   TIMESTAMPTZ NOT NULL DEFAULT now(),
            UNIQUE (chain, tx_hash, log_index)
        );
        ALTER TABLE bridge_deposits ADD COLUMN IF NOT EXISTS block_hash TEXT;
        """;

    private readonly NpgsqlDataSource _data = NpgsqlDataSource.Create(options.ConnectionString);

    public async Task EnsureSchemaAsync(CancellationToken ct)
    {
        await using NpgsqlConnection conn = await _data.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand(SchemaSql, conn);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Lowercase 0x addresses that may receive deposits on this chain.</summary>
    public async Task<List<string>> GetWatchedAddressesAsync(string chain, CancellationToken ct)
    {
        await using NpgsqlConnection conn = await _data.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT address FROM bridge_watch_addresses WHERE chain = @chain", conn);
        cmd.Parameters.AddWithValue("chain", chain);

        var addresses = new List<string>();
        await using NpgsqlDataReader reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            addresses.Add(reader.GetString(0));
        return addresses;
    }

    /// <summary>Last block fully scanned for this chain, or null if never scanned.</summary>
    public async Task<long?> GetCursorAsync(string chain, CancellationToken ct)
    {
        await using NpgsqlConnection conn = await _data.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT last_block FROM bridge_cursor WHERE chain = @chain", conn);
        cmd.Parameters.AddWithValue("chain", chain);

        object? value = await cmd.ExecuteScalarAsync(ct);
        return value is null or DBNull ? null : (long)value;
    }

    public async Task SetCursorAsync(string chain, long lastBlock, CancellationToken ct)
    {
        await using NpgsqlConnection conn = await _data.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO bridge_cursor (chain, last_block) VALUES (@chain, @block)
            ON CONFLICT (chain) DO UPDATE SET last_block = GREATEST(bridge_cursor.last_block, EXCLUDED.last_block)
            """, conn);
        cmd.Parameters.AddWithValue("chain", chain);
        cmd.Parameters.AddWithValue("block", lastBlock);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <returns>true if a new row was inserted; false if this deposit was already recorded.</returns>
    public async Task<bool> InsertConfirmedAsync(
        string chain, string txHash, int logIndex, long blockNumber, string blockHash, string token, string toAddress, string amount, CancellationToken ct)
    {
        await using NpgsqlConnection conn = await _data.OpenConnectionAsync(ct);
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO bridge_deposits (chain, tx_hash, log_index, block_number, block_hash, token, to_address, amount, status)
            VALUES (@chain, @tx, @idx, @block, @hash, @token, @to, CAST(@amount AS NUMERIC(78,0)), 'confirmed')
            ON CONFLICT (chain, tx_hash, log_index) DO NOTHING
            """, conn);
        cmd.Parameters.AddWithValue("chain", chain);
        cmd.Parameters.AddWithValue("tx", txHash);
        cmd.Parameters.AddWithValue("idx", logIndex);
        cmd.Parameters.AddWithValue("block", blockNumber);
        cmd.Parameters.AddWithValue("hash", blockHash);
        cmd.Parameters.AddWithValue("token", token);
        cmd.Parameters.AddWithValue("to", toAddress);
        cmd.Parameters.AddWithValue("amount", amount);
        return await cmd.ExecuteNonQueryAsync(ct) == 1;
    }

    public ValueTask DisposeAsync() => _data.DisposeAsync();
}

# Bridge deposit watcher (phase 2, testnet only)

> **Revised.** The first version recorded a deposit as `pending` as soon as it appeared and confirmed it later
> by block number alone. A transfer removed by a reorg therefore stayed in the table and later became
> `confirmed` (reproduced with a simulated chain). The watcher now scans only blocks that already have the
> required confirmations and stores each deposit directly as `confirmed`.

Watches an EVM chain for ERC-20 `Transfer` logs sent to watched deposit addresses.
Records each one in `bridge_deposits` as `confirmed`, once its block has enough confirmations on top of it.
Phase 3 (minting `MUSDT` on MimzChain) is not implemented yet.

## Enable

Off by default. The watcher starts only when `MIMZ_BRIDGE_ENABLED=1`. When enabled, every variable below is required and invalid values stop startup.

| Variable | Meaning |
|---|---|
| `MIMZ_BRIDGE_ENABLED` | Must be `1` to turn the watcher on. |
| `MIMZ_BRIDGE_BNB_RPC` | JSON-RPC URL of the BNB testnet node. Keep it in `/etc/mimzchain/env`, never in the repo. |
| `MIMZ_BRIDGE_BNB_TOKEN` | ERC-20 (USDT) contract address, `0x` + 40 hex. Confirm it from the official source before use. |
| `MIMZ_BRIDGE_BNB_CHAIN_ID` | Expected chain id. At startup the watcher compares it with `eth_chainId` and stops on mismatch. Confirm the value from official docs. |
| `MIMZ_BRIDGE_BNB_CONFIRMATIONS` | Blocks required before `confirmed`. Confirm the value from official docs. |
| `MIMZ_BRIDGE_BNB_START_BLOCK` | First block to scan on the first run. |
| `MIMZ_PG_CONNECTION` | Existing Postgres connection string (same as the app). |

## Tables (created automatically)

- `bridge_cursor`: last fully scanned block per chain.
- `bridge_watch_addresses`: deposit addresses and their owner (`chain`, `address`, `owner`). Address generation is not implemented yet. Rows must be inserted by hand for now.
- `bridge_deposits`: one row per `(chain, tx_hash, log_index)`, with the `block_hash` it was seen in (phase 3 must re-check it before minting). Status: `confirmed`, then `minted` or `failed` (`pending` is kept in the CHECK list but no longer used).

## Safety notes

- A malformed log stops the scan without advancing the cursor, so the error stays visible in the logs.
- A failed scan is logged and retried every 15 s. It never stops the web app.
- Re-scanning a chunk is safe because of the unique key. The cursor never moves backwards (`GREATEST`).
- Watched addresses are queried in batches of 100 and blocks in chunks of 500, so provider limits are not hit.
- **A new watch address is not back-filled.** The cursor is per chain, so deposits to an address from blocks the cursor has already passed are never seen. Register an address before showing it to a user.
- Reorgs deeper than the confirmation count are still not handled. This is accepted only for testnet.
- The RPC URL is not logged by this code, but HTTP exception messages may include the host.

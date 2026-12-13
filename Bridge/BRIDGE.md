# Bridge deposit watcher (phase 2, testnet only)

Watches an EVM chain for ERC-20 `Transfer` logs sent to watched deposit addresses.
Records each one as `pending` in `bridge_deposits`, then marks it `confirmed` after enough blocks.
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
- `bridge_deposits`: one row per `(chain, tx_hash, log_index)`, status `pending`, `confirmed`, `minted` or `failed`.

## Safety notes

- A malformed log stops the scan without advancing the cursor, so the error stays visible in the logs.
- A failed scan is logged and retried every 15 s. It never stops the web app.
- Re-scanning a chunk is safe because of the unique key.
- Reorgs deeper than the confirmation count are not handled. This is accepted only for testnet.
- The RPC URL is not logged by this code, but HTTP exception messages may include the host.

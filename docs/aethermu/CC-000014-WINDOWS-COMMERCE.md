# Windows Commerce runtime · CC-000014

2026-12-13. The acceptance server uses the verified Startup binary from build 9470600b, OpenMU baseline a572fb4be and the isolated clone unified_shop_lab_v34_marketplace_acceptance.

## Windows launch

1. Confirm that the existing PostgreSQL relay publishes only 127.0.0.1:55434, that its upstream is the dedicated clone, and that PostgreSQL accepts connections. Confirm the clone ID and lab identity before selecting runtime credentials.
2. Run the checked-in PowerShell script as a standalone command from the authorized Windows shell. Keep RuntimeRoot outside the repository. It will contain the isolated server stage, logs and local connection configuration. SourceRoot is this OpenMU checkout. BuildRoot is the existing gameplay-final-v3 Windows build directory. WebsiteAccountId is an authorized fixture identity, 901 in the CC-000014 lab.
3. Accept readiness only after the process owns all expected loopback sockets and an authenticated POST to /internal/marketplace/browse returns 200. Enable SaveAcceptanceToken only for test calls from the same Windows account. The file is DPAPI protected.
4. For a database restart drill, wait for the full PostgreSQL checkpoint and startup recovery. Explicitly allow a suitably long Docker stop timeout. Check SQL readiness before starting the Windows host. Recheck the catalog, original item ID and durability data, buyer/seller wallets and single Treasury ledger entry after startup.

The standalone launcher ran under the effective local-machine RemoteSigned setting with both policy scopes undefined. A previous compound process command was rejected by the Codex command gate before PowerShell started, with no identifiable rule in the supplied error. The effective Codex execution configuration reported danger-full-access and approval never. A separate PostgreSQL 28P01 occurred after successful Windows process start when the source XML still carried the old clone password. The launcher obtains the authenticated clone's configured credential without printing it.

CC-000015 can use the same launch and verification sequence with its own verified build, dedicated container and database identity, ports, credentials and native acceptance probe. The CC-000014 script pins its own fixture identity.

## Acceptance evidence

- Two simultaneous native protocol logins and world entries for isolated fixture accounts. Authenticated catalog and inventory returned HTTP 200.
- Initial listing returned HTTP 503 with NOT_ITEM_OWNER. The clone's vendor item RLS policy excluded the Marketplace custody owner. Applying fixture-only SELECT and UPDATE policies for both test inventories and their escrow storage enabled the listing. Existing RLS remained enabled. This scope is specific to the acceptance fixture.
- Listing 53a9cc0b-4bad-467f-b5b6-e845d8728110. Purchase a699253e-1255-4485-a1aa-f1db1692941c. Buyer 1000 → 900 AC, seller 0 → 95 AC, Treasury 0 → 5 AC. Exactly one Treasury ledger row for the purchase. Buy replay and delivery retry both returned COMPLETED. Original item 08c6b8f6-8845-475d-9158-60f604d1f991 appeared once in the buyer inventory, with an identical stored item snapshot excluding inventory location. The fixture item had zero option and set rows.
- A second listing reproduced the insufficient-funds defect. The buy returned INSUFFICIENT_FUNDS and both reservation and listing remained RESERVED. Seller cancel returned NOT_CANCELLABLE twice. The fixture retains the reservation for diagnosis.
- Owner S6E3 visual status remains FAIL. Joint Siege payout and concurrent buyers are pending. Keep CC-000014 TESTING.

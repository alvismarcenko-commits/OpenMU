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
- A second listing reproduced the insufficient-funds defect. The buy returned INSUFFICIENT_FUNDS and both reservation and listing remained RESERVED. Seller cancel returned NOT_CANCELLABLE twice. The isolated Release-V34-InsufficientAcReservation.sql migration was then applied. The same failed attempt returned INSUFFICIENT_FUNDS, marked the reservation CANCELLED and reopened the listing ACTIVE. The untouched settlement row remained PENDING, with zero Treasury ledger rows or wallet movements for that attempt. Repeating the purchase returned INVALID_PURCHASE_STATE. Seller cancellation and replay returned CANCELLED and ALREADY_CANCELLED with one item in the seller inventory.
- A second completed 100 AC purchase used an item with one actual option row. The original item ID and the item, option and set snapshots matched after delivery.
- A third trade pitted two simultaneous authenticated buyers against that listing. One returned COMPLETED and one LISTING_NOT_ACTIVE. The listing generated one 5 AC Treasury credit. The winning inventory contained the original item and its original option. The non-winning wallet remained at 1000 AC. An unconfigured Legacy request returned HTTP 400 INVALID_REALM. Three successful purchases generated three Origin Treasury rows totaling 15 AC.
- The GameServer/Gateway process and isolated PostgreSQL container were restarted after the initial trade. PostgreSQL required interrupted-shutdown recovery after the default stop timeout. After recovery the authenticated catalog returned HTTP 200. The first purchase stayed COMPLETED, its item snapshot matched and there was exactly one 5 AC credit. Wallet balances at that checkpoint were 900/95/5.
- The verified Commerce Refresh client started against 127.0.0.1:64616. Both Windows UI activation attempts timed out. Owner S6E3 visual status remains FAIL. Joint native Siege → Guild Treasury payout and crash injection at intermediate transaction boundaries are pending. Keep CC-000014 TESTING.

## Continuation checkpoint · 2026-12-13

| Gate | Result | Evidence |
|---|---|---|
| S6E3 seller and buyer screenshots | BLOCKED | Verified executable SHA-256 DC9AB82F1F55E72EB6EA346E2E7ED7232C37100C7D9C60127932A2E9B2C769FD, config 127.0.0.1:64616. Client launched and exposed one MU Online window. Activation timed out twice. Windows had no lab listeners on 55434, 64616 or 64680. No transaction screenshots. |
| Crash after reservation | BLOCKED | Both Docker contexts returned missing named pipe. Existing NativeProcessRecoveryTests checkpoint before-payment is placed after reserve; no new run against this lab. |
| Crash after settlement, before delivery | BLOCKED | Existing after-payment/before-delivery checkpoint is placed after confirmed settlement; no new run against this lab. The earlier completed-trade restart remains a separate result. |
| Marketplace → native Siege → Guild Treasury | BLOCKED | Previous Marketplace credit a699253e-1255-4485-a1aa-f1db1692941c remains upstream evidence. Source comparison found CC-000014 origin routing and case-sensitive CC-000015 Alpha Origin binding and payout wallet lookup. One canonical realm key must be verified for the shared instance. No native cycle or shared payout was observed. |

### Ziņa īpašniekam · viena manuālā S6E3 pārbaude

1. Sāc pēc tam, kad esošajai izolētajai videi atkal pieejams PostgreSQL uz 127.0.0.1:55434, spēles savienojums uz 127.0.0.1:64616 un autentificēts Gateway katalogs uz 127.0.0.1:64680 atbild HTTP 200. Šajā sesijā abi Docker konteksti ziņoja par nepieejamu servera kanālu.
2. Atver divas esošā Client-Gameplay-V3.4-CommerceLab/Main-Commerce-Refresh.exe instances no šīs pašas klienta mapes. Ielogojies ar izolētajiem cc14seller un cc14buyer testa kontiem un izvēlies CC14Seller un CC14Buyer. Izmanto testa kontu akreditācijas datus, kas jau glabājas lokāli. Attēlos paroles neiekļauj.
3. Ar abiem tēliem spēles pasaulē pārdevēja Marketplace skatā izvēlies vienu priekšmetu un izliec to par 100 AC. Uzņem pārdevēja attēlu ar tēlu, priekšmetu, cenu un aktīvo piedāvājumu. Pircēja Marketplace skatā atver to pašu piedāvājumu, apstiprini pirkumu un uzņem pircēja attēlu ar apstiprinājumu. Atver pircēja inventāru un uzņem trešo attēlu ar saņemto priekšmetu un tā opcijām. Ja apstiprinātajā klientā Marketplace skats nav pieejams, piefiksē konkrēto ekrānu un saglabā vārtu vērtējumu FAIL.
4. Pieraksti laiku, tēlus, piedāvājuma ID, pirkuma ID, priekšmeta ID un sasaisti tos ar trim attēliem un vienu +5 AC Treasury ierakstu. Izsaki jaunu vizuālo vērtējumu tikai par faktiski redzēto.

For each crash drill, capture the same purchase ID before interrupting the isolated test worker and replay against that ID after recovery. Record listing, reservation, settlement and delivery statuses, original item storage, buyer/seller balances and Treasury rows filtered by purchase ID. For the shared Siege test, start the selected Realm wallet at a known balance, capture the purchase ID and +5 credit, trigger the native Crown result, then record cycle ID, Guild wallet before/after, replay and a second Realm baseline. With an empty Castle Treasury before the 5 AC credit, Alpha first-place payout computes floor(5 × 50%) = 2 AC with 3 AC rollover. This is the expected result, pending execution.

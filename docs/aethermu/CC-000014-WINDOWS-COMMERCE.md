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

## Commerce runtime recovery drills · 2026-12-13

| Gate | Result | Observed evidence |
|---|---|---|
| Commerce startup | PASS | Existing isolated clone and relay. Verified build 9470600b, authenticated catalog HTTP 200 on initial boot and after both interruptions. Kestrel/Gateway 64680, ConnectServer 64616 and GameServer 64702 all on 127.0.0.1. |
| Interrupt after reservation | PASS for an unfunded buyer | Listing dfbf6ea4-4bf4-4938-9ca5-dde9e60d3776, purchase beb26ed5-0ea0-4edb-b095-37b8c6c27707, item 08c6b8f6-8845-475d-9158-60f604d1f991. A lock on the buyer wallet held the settlement call after the durable RESERVED/RESERVED/PENDING checkpoint. The isolated Windows process was stopped, then the test lock was released. The same purchase replay returned HTTP 409 INVALID_PURCHASE_STATE with listing ACTIVE, reservation CANCELLED, settlement PENDING, item still in escrow and zero purchase Treasury credits. Buyer/seller/Castle Treasury balances stayed 90/895/15 AC. Seller cancellation then returned the item. |
| Interrupt after settlement | PASS | Listing f507f905-ac74-4d3a-9300-3a786dff0614, purchase b9f3c5b1-110a-42bb-a8d0-6998d997cf85, item b7eca0ca-94c0-46d7-adc4-4e107a7ae372. A row lock on the escrow item held delivery. After stopping only the isolated process and cancelling its blocked database statement, the durable state was listing RESERVED, reservation DELIVERY_PENDING, settlement COMMITTED, item in escrow and one Treasury credit. Buyer/seller/Treasury balances moved 895/90/15 → 795/185/20 AC. After relaunch, two identical buys returned HTTP 200 COMPLETED. Final state SOLD/COMPLETED/COMMITTED, item once in buyer inventory with one option row, one Treasury credit and unchanged 795/185/20 AC balances. |
| S6E3 | BLOCKED · owner FAIL | Launched two approved MU Online clients against ready Commerce. The target window returned activate_window timeout twice. No graphical transaction screenshots were collected. |
| Shared Siege | BLOCKED on shared wallet | The Commerce acceptance DB returned realm origin, treasury wallet 00000000-0000-0000-0000-000000000001, balance 15 AC before the drills and 20 AC thereafter, and no siege_alpha_binding table. The separate cc000015_siege_alpha DB returned Origin, policy isolated-alpha-c, the same wallet UUID and 7 AC. These are distinct database rows. No joint native cycle, payout replay or other-Realm control was executed. |

### Ziņa īpašniekam · runtime gatavs manuālajai pārbaudei

Commerce klons atbild ar autentificētu HTTP 200, un abi apstiprinātie MU Online klienti tika atvērti. Izpildi iepriekš aprakstīto vienu manuālo S6E3 pārbaudi ar abiem testa kontiem. Šoreiz loga aktivizēšana atkal divreiz beidzās ar taimautu. Iepriekš esošie native protokola pierādījumi un jaunie avāriju scenāriji ir pārbaudīti, bet jaunam vizuālajam vērtējumam vajadzīgi trīs attēli no viena jauna grafiskā darījuma. CC-000014 paliek CRITICAL / TESTING, īpašnieka vērtējums FAIL.

## Shared Treasury continuation · 2026-12-13

Commerce uses lowercase origin in the isolated Marketplace clone. The Alpha payout binding uses Origin in the separate Siege clone. The acceptance adapter keeps Origin on Siege cycle and Guild records and maps only the matching Castle wallet operations to origin in the same Commerce database. It accepts a single nominated completed 100 AC purchase with one +5 AC fee, locks the wallet and limits the Alpha test pool to 5 AC. It reuses the existing Alpha distribution calculation. The external wallet balance and test-pool rollover are reported separately.

Test-SharedTreasuryAlpha.ps1 loaded the existing CC-000015 SQL migrations in a single transaction on the verified Commerce clone. Real Marketplace purchase b9f3c5b1-110a-42bb-a8d0-6998d997cf85 was linked to SQL test cycle abda504c-0b3d-45b7-9091-383237e765fb. Origin Guild test credit was +2 AC exactly once. The existing origin Castle wallet moved 20 → 18 AC inside the transaction. Payout and replay both returned 3 AC test-pool rollover. Legacy stayed 11 → 11 and an attempted Legacy payout with the Origin binding returned insufficient privilege. ROLLBACK restored the 20 AC balance and removed the temporary payout schema changes. The test cycle was supplied to the SQL function directly. The live native Crown → outbox → Guild Treasury path remains open.

The approved S6E3 client build opened both windows and one was activated at the Realm selection screen. Client source inspection established an APP/AC NPC store UI driven by /appshop ui and /acshop ui, and server-side player Marketplace operations driven by the authenticated Gateway. An equivalent in-game player listing and purchase path in this build remains unverified. No graphical trade was claimed.

### Ziņa īpašniekam · Shared Treasury un S6E3

Kopīgās Treasury sasaistes SQL pārbaude ir izturēta ar reāla Marketplace pirkuma 5 AC ierakstu. Izolētajā transakcijā bija viens 2 AC Guild kredīts, 3 AC pārpalikums un nemainīts Legacy kontroles atlikums. Transakcija atritināta. Native Crown cikla un noturīgas kopīgās izmaksas pierādījums vēl jāiegūst.

Abi S6E3 klienta logi ir atvērti. Pārdevēja un pircēja manuāla autentifikācija ir vajadzīga pirms saskarnes pārbaudes. Trīs darījuma attēli vēl nav iegūti. CC-000014 paliek CRITICAL / TESTING, S6E3 OWNER FAIL un CC-000015 TESTING.

## S6E3 connection diagnosis · 2026-12-13

The original approved Commerce client logs recorded a successful server list followed by disconnection, with no transition to the GameServer in those sessions. One client received its last list at 15:45:08.699 and its disconnect at 15:46:08.709. The other logged its last corresponding reply at 15:44:44.003 and the disconnect at 15:45:48.546. The isolated ConnectServer definitions on 64615 and 64616 both use a one-minute receive idle timeout. A fresh TCP connection to 127.0.0.1:64616 received four handshake bytes and, with no further traffic, returned EOF after 60.00 seconds. The source timeout path closes idle sessions after the configured interval.

Connection boundaries: the client first reaches the ConnectServer at 127.0.0.1:64616 to fetch and select a server. The game endpoint is 127.0.0.1:64702 for the Commerce probe. Join/LoginServer is hosted in-process as an ILoginServer singleton and has no separate client TCP listener in this launch. It handles account reservation once a game login is attempted. The private Marketplace Gateway is HTTP on 127.0.0.1:64680 and independently returned authenticated browse HTTP 200. Configure, launch and select the server in the test client promptly when the owner is ready to authenticate.

### Ziņa īpašniekam · savienojuma atkopšana

Abu iepriekšējo klientu atvienošana notika servera izvēles posmā. Izolētajā ConnectServer atkārtoti izmērītas 60.00 sekundes līdz dīkstāves savienojuma slēgšanai. Autentifikācija ar abiem testa kontiem un trīs Marketplace darbību ekrānattēli vēl ir nepieciešami. S6E3 statuss paliek OWNER FAIL.

Shared Treasury rollback pierādījumi saglabāti OpenMU 4642b4377. Pastāvīgais 50/30/20 attiecas uz kopējo attiecīgā Siege balvu fondu. Kopīgais native Crown, outbox, noturīga izmaksa un tās atkopšana vēl nav verificēti. Otro un trešo vietu nevar pieņemt bez objektīviem native klasifikācijas datiem.

**Pārdevēja un pircēja logi sagatavoti.** Abās lokālajās kopijās pārbaudīta apstiprinātā SHA-256 un 127.0.0.1:64616 konfigurācija. Pēc servera izvēles abos faktiskajos S6E3 logos redzams pieteikšanās dialogs. Abu klientu TCP savienojumi verificēti ESTABLISHED uz izolēto GameServer 127.0.0.1:64702. Īpašniekam nodota manuālā autentifikācija ar abiem testa kontiem. Kopīgās izmaksas un grafiskā darījuma vārti statusu saglabā.

### Ziņa īpašniekam · autentificētās S6E3 sesijas

Īpašnieks manuāli autentificēja CC14Seller un CC14Buyer, un abos izolētajos klienta logos faktiski redzēta Lorencia. Gateway inventory atbildēja abiem tēliem. Pircēja spēles inventārā redzēts agrāk piegādātais Saint Crossbow, item b7eca0ca-94c0-46d7-adc4-4e107a7ae372, ar opcijas rindu Gateway inventāra atbildē. Iepriekšējā darījuma listing f507f905-ac74-4d3a-9300-3a786dff0614, purchase b9f3c5b1-110a-42bb-a8d0-6998d997cf85. Saglabāts CC14-S6E3-buyer-inventory.jpg, SHA-256 C729EF7AB5AD3AAC2FBE406C3ADE9B567E0D35A21F967E7023A156FBFC548985.

Faktiski atvērtais MU Item Shop piedāvā W Coin C, W Coin P un Goblin Point preces. Klienta avotā atrasts arī atsevišķs personīgais veikals un APP/AC NPC veikala saskarne. Spēlētāju Marketplace ievietošanas un pirkšanas darbības verificētajā GameServer ir pieejamas privātā HTTP Gateway. Apstiprinātajā S6E3 klientā netika identificēts atbilstošs spēlētāju AC Marketplace ievietošanas un pirkšanas skats. Šajā sesijā jauns pirkums netika veikts. Inventāra attēls apliecina iepriekšējās piegādes redzamību. Piedāvājuma un pirkuma attēli paliek atvērti. S6E3 OWNER FAIL un CC-000014 CRITICAL / TESTING.

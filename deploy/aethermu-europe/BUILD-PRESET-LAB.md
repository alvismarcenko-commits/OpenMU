# Build preset lab contract

The native character is the source of truth for allocated and unspent attribute points. The BalticAetherMU adapter remains a separate test model. The lab plugin never reads its balances.

Apply migrations 004 and 005 to the provisioned, isolated PostgreSQL database before accepting players. Migration 005 retains rows in existing preset tables and adds a name with an empty default. Each slot is keyed by character, realm and number. Run the server with AETHER_LOCAL_STAGING=true and AETHER_BUILD_PRESET_LAB=true. The default is two slots. AETHER_BUILD_LAB_SLOTS accepts one through three and AETHER_BUILD_LAB_STAT_CAP can lower the per-stat signed client limit. The limit applies to preset operations. Legacy Ascension behavior remains available when the lab flag is off.

Commands: /build list, /build save <slot>, /build apply <slot>, /build rename <slot> <name>, /build delete <slot>, /build respec. All require a living character in a safe area with no duel, trade or open NPC. Lowering base attributes requires unequipping items. The plugin validates the selected class and replaces stats and the unspent pool under the existing player persistence lock. It resets partial combo progress and sends the existing base and derived stat refresh. A failed atomic write restores local values and disconnects to reload authoritative state.

The shared T03 changes carry retained reset points and the extended C-window Grand Reset counter. This branch adds no custom combat trigger or Season 6 client asset changes. The existing native combat engine remains authoritative. The separate BalticAetherMU Draft PR #44 contains the 21 dormant custom definitions and their model tests.

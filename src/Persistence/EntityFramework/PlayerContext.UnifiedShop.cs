// <copyright file="PlayerContext.UnifiedShop.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace MUnique.OpenMU.Persistence.EntityFramework;

using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.EntityFrameworkCore;
using MUnique.OpenMU.DataModel;
using MUnique.OpenMU.Persistence.EntityFramework.Model;

/// <summary>Atomic system-shop operations within the existing native character boundary.</summary>
internal partial class PlayerContext : IUnifiedShopPurchaseContext
{
    /// <inheritdoc />
    public async ValueTask<UnifiedShopPurchaseResult> PurchaseUnifiedShopAsync(
        DataModel.Entities.Character character,
        Guid account,
        string realm,
        string nonce,
        string currency,
        string productId,
        Guid requestKey,
        long expectedRevision,
        int expectedPrice,
        Func<string, Func<Type, object>, CancellationToken, ValueTask<DataModel.Entities.Item?>> materialize,
        CancellationToken cancellationToken = default)
    {
        if (!this.Context.Database.GetDbConnection().Database.StartsWith("unified_shop_lab_", StringComparison.Ordinal)
            || realm is not ("origin" or "legacy" or "evolution" or "ascension") || currency is not ("APP" or "AC")
            || account == Guid.Empty || requestKey == Guid.Empty || expectedRevision < 1 || expectedPrice < 1
            || !Regex.IsMatch(productId, "^[a-z0-9][a-z0-9-]{0,63}$", RegexOptions.CultureInvariant))
        {
            throw new InvalidOperationException("Invalid or non-laboratory native purchase.");
        }

        var characterId = ((Character)character).Id;
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{realm}|{account}|{characterId}|{currency}|{productId}|{expectedRevision}|{expectedPrice}")));
        var result = new UnifiedShopPurchaseResult("UNAVAILABLE", Guid.Empty, null, 0);
        bool stagedPurchase = false;
        await this.SaveCharacterExchangeCoreAsync(
        character,
        (_, _, _) =>
        {
            ShopCrashProbe("after_item_save");
            return ValueTask.CompletedTask;
        },
        cancellationToken,
        async (connection, transaction, token) =>
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            Add(command, "realm", realm);
            Add(command, "nonce", nonce);
            Add(command, "account", account);
            Add(command, "character", characterId);
            Add(command, "key", requestKey);
            Add(command, "currency", currency);
            Add(command, "product", productId);
            command.CommandText = "SELECT realm FROM shop_admin.lab_identity WHERE realm=@realm AND nonce=@nonce";
            if (await command.ExecuteScalarAsync(token).ConfigureAwait(false) is null)
            {
                throw new InvalidOperationException("Realm identity mismatch.");
            }

            command.CommandText = "SELECT \"AccountId\" FROM data.\"Character\" WHERE \"Id\"=@character";
            if (await command.ExecuteScalarAsync(token).ConfigureAwait(false) is not Guid owner || owner != account)
            {
                throw new InvalidOperationException("Native character ownership mismatch.");
            }

            // Same character lock as GR was already acquired by the shared exchange boundary.
            command.CommandText = "SELECT fingerprint,id,item_id,price FROM shop_admin.system_purchases WHERE realm=@realm AND account_id=@account AND request_key=@key FOR UPDATE";
            await using (var receipt = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                if (await receipt.ReadAsync(token).ConfigureAwait(false))
                {
                    if (receipt.GetString(0) != fingerprint)
                    {
                        throw new InvalidOperationException("Idempotency key conflict.");
                    }

                    result = new("COMMITTED", receipt.GetGuid(1), receipt.GetGuid(2), receipt.GetInt32(3));
                    return;
                }
            }

            command.CommandText = "SELECT revenue_mode FROM shop_admin.execution_rules WHERE realm=@realm AND currency=@currency AND enabled FOR SHARE";
            if (await command.ExecuteScalarAsync(token).ConfigureAwait(false) is not string mode || mode != "TEST_ESCROW_ONLY")
            {
                throw new InvalidOperationException("System shop execution is not enabled for this isolated test.");
            }

            command.CommandText = "SELECT revision,document::text FROM shop_admin.catalog_current WHERE kind=@currency FOR SHARE";
            long revision;
            string document;
            await using (var catalog = await command.ExecuteReaderAsync(token).ConfigureAwait(false))
            {
                if (!await catalog.ReadAsync(token).ConfigureAwait(false))
                {
                    throw new InvalidOperationException("Catalog missing.");
                }

                revision = catalog.GetInt64(0);
                document = catalog.GetString(1);
            }

            using var parsed = JsonDocument.Parse(document);
            var products = parsed.RootElement.GetProperty("products").EnumerateArray().Where(p => p.GetProperty("id").GetString() == productId).ToArray();
            if (revision != expectedRevision || parsed.RootElement.GetProperty("currency").GetString() != currency
                || !parsed.RootElement.GetProperty("available").GetBoolean() || products.Length != 1
                || !products[0].GetProperty("enabled").GetBoolean() || products[0].GetProperty("price").GetInt32() != expectedPrice)
            {
                result = new("STALE_QUOTE", Guid.Empty, null, expectedPrice);
                return;
            }

            var product = products[0];
            Add(command, "definition", product.GetProperty("item").GetProperty("DefinitionId").GetGuid());
            command.CommandText = "SELECT \"Id\" FROM config.\"ItemDefinition\" WHERE \"Id\"=@definition AND \"IsActive\" FOR SHARE";
            if (await command.ExecuteScalarAsync(token).ConfigureAwait(false) is null)
            {
                throw new InvalidOperationException("Native item definition inactive.");
            }

            command.CommandText = currency == "APP"
                ? "SELECT balance::text FROM aether_prestige.characters WHERE realm=@realm AND character_id=@character AND migration_state='approved' FOR UPDATE"
                : "SELECT balance::text FROM aether_marketplace.ac_wallet WHERE realm=@realm AND account_id=@account FOR UPDATE";
            var balanceValue = await command.ExecuteScalarAsync(token).ConfigureAwait(false);
            if (balanceValue is null || BigInteger.Parse((string)balanceValue) < expectedPrice)
            {
                result = new("INSUFFICIENT_FUNDS", Guid.Empty, null, expectedPrice);
                return;
            }

            // Before any tracked item is created, compare every original native inventory row.
            var stored = await this.Context.Set<Character>().AsNoTracking().Where(c => c.Id == characterId)
                .SelectMany(c => c.RawInventory.RawItems).OrderBy(i => i.Id).Select(i => new { i.Id, i.ItemSlot, i.Level, i.Durability }).ToListAsync(token).ConfigureAwait(false);
            var original = character.Inventory!.Items.Cast<Item>().Select(i => new
            {
                i.Id,
                ItemSlot=this.Context.Entry(i).Property(x => x.ItemSlot).OriginalValue,
                Level=this.Context.Entry(i).Property(x => x.Level).OriginalValue,
                Durability=this.Context.Entry(i).Property(x => x.Durability).OriginalValue,
            }).OrderBy(i => i.Id).ToList();
            if (!stored.SequenceEqual(original))
            {
                throw new InvalidOperationException("Native inventory is stale; reconnect.");
            }

            // The context's non-reentrant lock is already owned here. Do not call
            // IContext.CreateNew, which would acquire it again. Scope this factory
            // to this trusted materialization callback and to the two item entity types.
            bool factoryActive = true;
            bool createdEntity = false;
            object CreateLocked(Type type)
            {
                if (!factoryActive || (type != typeof(DataModel.Entities.Item) && type != typeof(DataModel.Entities.ItemOptionLink)))
                {
                    throw new InvalidOperationException("Invalid native shop entity factory use.");
                }

                var entity = typeof(CachingEntityFrameworkContext).Assembly.CreateNew(type);
                this.Context.Add(entity);
                createdEntity = true;
                return entity;
            }

            DataModel.Entities.Item? item;
            try
            {
                item = await materialize(product.GetRawText(), CreateLocked, token).ConfigureAwait(false);
            }
            finally
            {
                factoryActive = false;
            }

            if (item is null)
            {
                if (createdEntity)
                {
                    throw new InvalidOperationException("Incomplete native delivery; reconnect and discard tracked entities.");
                }

                result = new("INVENTORY_FULL", Guid.Empty, null, expectedPrice);
                return;
            }

            if (item is not Item persistent || persistent.Id == Guid.Empty || this.Context.Entry(persistent).State != EntityState.Added
                || character.Inventory is null || !character.Inventory.Items.Contains(item) || item.ItemSlot < InventoryConstants.EquippableSlotsCount
                || item.ItemSlot >= InventoryConstants.FirstStoreItemSlotIndex
                || item.Definition is not IIdentifiable definition || definition.Id != product.GetProperty("item").GetProperty("DefinitionId").GetGuid())
            {
                throw new InvalidOperationException("Invalid tracked native delivery.");
            }

            // Validate the materialized layout while the shared character transaction owns the lock.
            // Failure rolls back the staged item before any money or receipt is written.
            ValidateShopInventoryFootprints(character.Inventory.Items, character.InventoryExtensions);

            var purchase = Guid.NewGuid();
            var before = BigInteger.Parse((string)balanceValue);
            Add(command, "purchase", purchase);
            Add(command, "item", persistent.Id);
            Add(command, "price", expectedPrice);
            Add(command, "before", before.ToString());
            Add(command, "after", (before - expectedPrice).ToString());
            Add(command, "fingerprint", fingerprint);
            Add(command, "reference", "system-shop:test:" + purchase);
            Add(command, "revision", revision);
            ShopCrashProbe("before_debit");
            if (currency == "APP")
            {
                command.CommandText = "UPDATE aether_prestige.characters SET balance=balance-@price,revision=revision+1 WHERE realm=@realm AND character_id=@character AND balance>=@price";
                if (await command.ExecuteNonQueryAsync(token).ConfigureAwait(false) != 1)
                {
                    throw new InvalidOperationException("APP balance changed.");
                }

                command.CommandText = "INSERT INTO aether_prestige.ledger(id,realm,character_id,operation_id,kind,delta,reference,created_at) VALUES(@purchase,@realm,@character,@key::text,'purchase',-@price,@reference,extract(epoch from now())::bigint)";
            }
            else
            {
                command.CommandText = "UPDATE aether_marketplace.ac_wallet SET balance=balance-@price,updated_at=now() WHERE realm=@realm AND account_id=@account AND balance>=@price";
                if (await command.ExecuteNonQueryAsync(token).ConfigureAwait(false) != 1)
                {
                    throw new InvalidOperationException("AC balance changed.");
                }

                command.CommandText = "INSERT INTO aether_marketplace.ac_wallet_ledger(operation_id,realm,account_id,amount,balance_before,balance_after,operation_type,reference) VALUES(@purchase,@realm,@account,-@price,@before::bigint,@after::bigint,'DEBIT',@reference)";
            }

            await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            ShopCrashProbe("after_debit");

            // Explicit TEST escrow. No Marketplace settlement/commission/Treasury function is called.
            command.CommandText = "INSERT INTO shop_admin.test_revenue(realm,currency,balance) VALUES(@realm,@currency,@price) ON CONFLICT(realm,currency) DO UPDATE SET balance=shop_admin.test_revenue.balance+excluded.balance; INSERT INTO shop_admin.system_purchases(id,realm,currency,account_id,character_id,request_key,product_id,catalog_revision,price,item_id,fingerprint) VALUES(@purchase,@realm,@currency,@account,@character,@key,@product,@revision,@price,@item,@fingerprint)";
            await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
            stagedPurchase = true;
            result = new("COMMITTED", purchase, persistent.Id, expectedPrice);
        }, () => stagedPurchase).ConfigureAwait(false);
        if (stagedPurchase)
        {
            ShopCrashProbe("after_commit");
        }

        return result;
    }

    private static void ValidateShopInventoryFootprints(IEnumerable<DataModel.Entities.Item> items, int extensions)
    {
        var occupied = new HashSet<int>();
        var firstSlot = InventoryConstants.EquippableSlotsCount;
        var extensionStart = InventoryConstants.FirstExtensionItemSlotIndex;
        var columns = InventoryConstants.RowSize;
        var extensionRows = InventoryConstants.RowsOfOneExtension;
        var extensionSize = columns * extensionRows;
        var extensionCount = Math.Clamp(extensions, 0, InventoryConstants.MaximumNumberOfExtensions);

        foreach (var item in items)
        {
            if (item.ItemSlot < firstSlot || item.ItemSlot >= InventoryConstants.FirstStoreItemSlotIndex)
            {
                continue;
            }

            var page = item.ItemSlot < extensionStart ? -1 : (item.ItemSlot - extensionStart) / extensionSize;
            var pageStart = page < 0 ? firstSlot : extensionStart + page * extensionSize;
            var pageRows = page < 0 ? InventoryConstants.InventoryRows : extensionRows;
            var row = (item.ItemSlot - pageStart) / columns;
            var column = (item.ItemSlot - pageStart) % columns;
            if (page >= extensionCount || item.Definition is not { Width: > 0, Height: > 0 } definition
                || row + definition.Height > pageRows || column + definition.Width > columns)
            {
                throw new InvalidOperationException("Native shop inventory item exceeds an enabled inventory page.");
            }

            for (var y = 0; y < definition.Height; y++)
            {
                for (var x = 0; x < definition.Width; x++)
                {
                    if (!occupied.Add(item.ItemSlot + y * columns + x))
                    {
                        throw new InvalidOperationException("Native shop inventory item footprints overlap.");
                    }
                }
            }
        }
    }

    private static void ShopCrashProbe(string phase)
    {
        if (Environment.GetEnvironmentVariable("AETHER_SHOP_TEST_FAULT") == phase)
        {
            // Abrupt exit deliberately bypasses finally/disposal, without launching Windows crash UI.
            Environment.Exit(86);
        }
    }
}

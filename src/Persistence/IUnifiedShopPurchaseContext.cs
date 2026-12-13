// <copyright file="IUnifiedShopPurchaseContext.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace MUnique.OpenMU.Persistence;

using System.Threading;
using MUnique.OpenMU.DataModel.Entities;

/// <summary>Trusted game-server entry point; no website or client identity is accepted.</summary>
public interface IUnifiedShopPurchaseContext
{
    /// <summary>Atomically persists the approved currency debit, native item and receipt.</summary>
    /// <param name="character">The authenticated native character.</param>
    /// <param name="account">The authenticated native account identity.</param>
    /// <param name="realm">The server-configured Realm.</param>
    /// <param name="nonce">The private laboratory identity.</param>
    /// <param name="currency">APP or AC, without conversion.</param>
    /// <param name="productId">The server catalog product identity.</param>
    /// <param name="requestKey">The stable idempotency key.</param>
    /// <param name="expectedRevision">The catalog revision shown to the player.</param>
    /// <param name="expectedPrice">The price shown to the player.</param>
    /// <param name="materialize">The trusted materializer and scoped entity factory.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The committed receipt or a decline without a debit.</returns>
    ValueTask<UnifiedShopPurchaseResult> PurchaseUnifiedShopAsync(
        Character character,
        Guid account,
        string realm,
        string nonce,
        string currency,
        string productId,
        Guid requestKey,
        long expectedRevision,
        int expectedPrice,
        Func<string, Func<Type, object>, CancellationToken, ValueTask<Item?>> materialize,
        CancellationToken cancellationToken = default);
}

/// <summary>A durable native purchase result.</summary>
/// <param name="Status">The machine-readable outcome.</param>
/// <param name="PurchaseId">The durable receipt identity.</param>
/// <param name="ItemId">The original native item identity, if committed.</param>
/// <param name="Price">The authoritative catalog price.</param>
public sealed record UnifiedShopPurchaseResult(string Status, Guid PurchaseId, Guid? ItemId, int Price);

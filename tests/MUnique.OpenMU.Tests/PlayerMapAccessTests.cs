// <copyright file="PlayerMapAccessTests.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace MUnique.OpenMU.Tests;

using System.Runtime.InteropServices;
using MUnique.OpenMU.DataModel.Configuration;
using MUnique.OpenMU.GameLogic;
using MUnique.OpenMU.GameLogic.PlugIns;

/// <summary>Tests the map access check shared by ordinary warp paths.</summary>
[TestFixture]
public class PlayerMapAccessTests
{
    /// <summary>A rejected warp keeps the player on the original map and position.</summary>
    [Test]
    public async ValueTask RejectedWarpLeavesPlayerOnOriginalMapAsync()
    {
        var player = await PlayerTestHelper.CreatePlayerAsync().ConfigureAwait(false);
        var originalMap = player.CurrentMap;
        var originalPosition = player.Position;
        var destination = new GameMapDefinition { Name = "Private map", Number = 100, IsActive = true };
        player.GameContext.PlugInManager.RegisterPlugInAtPlugInPoint<IPlayerMapAccessPlugIn>(new DenyMapPlugIn(destination));

        await player.WarpToAsync(new ExitGate
        {
            Map = destination,
            X1 = 77,
            X2 = 77,
            Y1 = 88,
            Y2 = 88,
        }).ConfigureAwait(false);

        Assert.That(player.CurrentMap, Is.SameAs(originalMap));
        Assert.That(player.Position, Is.EqualTo(originalPosition));
    }

    [Guid("1B92270B-6E1B-489A-B245-D1DD71D1B917")]
    private sealed class DenyMapPlugIn(GameMapDefinition map) : IPlayerMapAccessPlugIn
    {
        public ValueTask CheckAccessAsync(Player player, GameMapDefinition destination, PlayerMapAccess access)
        {
            if (ReferenceEquals(destination, map))
            {
                access.Deny();
            }

            return ValueTask.CompletedTask;
        }
    }
}

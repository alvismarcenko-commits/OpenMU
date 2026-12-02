// <copyright file="PlayerContext.BuildPresets.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace MUnique.OpenMU.Persistence.EntityFramework;

using Microsoft.EntityFrameworkCore;
using MUnique.OpenMU.Persistence.EntityFramework.Model;

internal partial class PlayerContext : ILabBuildPresetContext
{
    /// <inheritdoc />
    public async ValueTask<(int ClassNumber, int[] Targets)?> ReadBuildPresetAsync(DataModel.Entities.Character character, int slot)
    {
        var result = await this.ReadBuildCoreAsync(character, "ascension", slot, false).ConfigureAwait(false);
        return result is { } preset ? (preset.ClassNumber, preset.Targets) : null;
    }

    /// <inheritdoc />
    public async ValueTask<(int ClassNumber, int[] Targets, string Name)?> ReadNamedBuildAsync(DataModel.Entities.Character character, string realm, int slot)
        => await this.ReadBuildCoreAsync(character, realm, slot, true).ConfigureAwait(false);

    private async ValueTask<(int ClassNumber, int[] Targets, string Name)?> ReadBuildCoreAsync(DataModel.Entities.Character character, string realm, int slot, bool includeName)
    {
        this.EnsurePrestigeStagingDatabase();
        using var contextLock = await this.LockAsync(default).ConfigureAwait(false);
        this.EnsureExchangeContextValid();
        await this.Context.Database.OpenConnectionAsync().ConfigureAwait(false);
        try
        {
            await using var command = this.Context.Database.GetDbConnection().CreateCommand();
            command.CommandText = $"""
                SELECT class_number, targets, {(includeName ? "name" : "''")} FROM aether_build.presets
                WHERE character_id=@character AND realm=@realm AND slot=@slot
                """;
            Add(command, "character", ((Character)character).Id);
            Add(command, "slot", slot);
            Add(command, "realm", realm);
            await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
            return await reader.ReadAsync().ConfigureAwait(false) ? (reader.GetInt32(0), await reader.GetFieldValueAsync<int[]>(1).ConfigureAwait(false), reader.GetString(2)) : null;
        }
        finally
        {
            await this.Context.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async ValueTask SaveBuildPresetAsync(DataModel.Entities.Character character, int slot, int classNumber, int[] targets)
        => await this.SaveNamedBuildAsync(character, "ascension", slot, classNumber, targets).ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask SaveNamedBuildAsync(DataModel.Entities.Character character, string realm, int slot, int classNumber, int[] targets)
    {
        this.EnsurePrestigeStagingDatabase();
        using var contextLock = await this.LockAsync(default).ConfigureAwait(false);
        this.EnsureExchangeContextValid();
        await this.Context.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO aether_build.presets (character_id, realm, slot, class_number, targets)
            VALUES ({((Character)character).Id}, {realm}, {slot}, {classNumber}, {targets})
            ON CONFLICT (character_id, realm, slot) DO UPDATE
            SET class_number=EXCLUDED.class_number, targets=EXCLUDED.targets
            """).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public ValueTask<bool> RenameBuildAsync(DataModel.Entities.Character character, string realm, int slot, string name)
        => this.ChangeNamedBuildAsync($"UPDATE aether_build.presets SET name={name} WHERE character_id={((Character)character).Id} AND realm={realm} AND slot={slot}");

    /// <inheritdoc />
    public ValueTask<bool> DeleteBuildAsync(DataModel.Entities.Character character, string realm, int slot)
        => this.ChangeNamedBuildAsync($"DELETE FROM aether_build.presets WHERE character_id={((Character)character).Id} AND realm={realm} AND slot={slot}");

    private async ValueTask<bool> ChangeNamedBuildAsync(FormattableString sql)
    {
        this.EnsurePrestigeStagingDatabase();
        using var contextLock = await this.LockAsync(default).ConfigureAwait(false);
        this.EnsureExchangeContextValid();
        return await this.Context.Database.ExecuteSqlInterpolatedAsync(sql).ConfigureAwait(false) == 1;
    }
}

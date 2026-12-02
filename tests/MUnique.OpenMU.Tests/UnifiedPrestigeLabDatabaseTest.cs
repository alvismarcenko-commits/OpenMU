// <copyright file="UnifiedPrestigeLabDatabaseTest.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace MUnique.OpenMU.Tests;

using MUnique.OpenMU.Persistence.EntityFramework;

/// <summary>Verifies that the unified host can opt into one private Shop and Prestige database.</summary>
public class UnifiedPrestigeLabDatabaseTest
{
    private const string Database = "unified_shop_lab_native_runtime_final";

    /// <summary>Validates the loopback, database name, and staging constraints together.</summary>
    /// <param name="database">The database requested by the context.</param>
    /// <param name="host">The host configured in the native connection.</param>
    /// <param name="staging">The local staging setting.</param>
    /// <param name="configuredDatabase">The exact database opted in by the host.</param>
    /// <param name="expected">Whether the binding should be accepted.</param>
    [TestCase(Database, "127.0.0.1", "true", Database, true)]
    [TestCase(Database, "::1", "true", Database, true)]
    [TestCase(Database, "192.0.2.1", "true", Database, false)]
    [TestCase(Database, "127.0.0.1,192.0.2.1", "true", Database, false)]
    [TestCase(Database, "127.0.0.1", null, Database, false)]
    [TestCase(Database, "127.0.0.1", "true", null, false)]
    [TestCase(Database, "127.0.0.1", "true", "unified_shop_lab_native_runtime_other", false)]
    [TestCase("unified_shop_lab_origin", "127.0.0.1", "true", "unified_shop_lab_origin", false)]
    public void RequiresExplicitLoopbackBinding(string database, string host, string? staging, string? configuredDatabase, bool expected)
    {
        using var connection = new Npgsql.NpgsqlConnection($"Host={host};Port=61432;Database={database}");
        Assert.That(PlayerContext.IsUnifiedPrestigeLabDatabase(connection, staging, configuredDatabase), Is.EqualTo(expected));
    }
}

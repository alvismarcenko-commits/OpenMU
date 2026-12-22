// <copyright file="EconomyPostgreSqlRestartTests.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace MUnique.OpenMU.Tests;

using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using MUnique.OpenMU.GameLogic;
using MUnique.OpenMU.GameLogic.Views;
using MUnique.OpenMU.GameServer;
using MUnique.OpenMU.GameServer.MessageHandler.Duel;
using MUnique.OpenMU.GameServer.MessageHandler.Messenger;
using MUnique.OpenMU.Network.Packets.ClientToServer;
using MUnique.OpenMU.Persistence;
using MUnique.OpenMU.Persistence.EntityFramework;
using MUnique.OpenMU.Persistence.EntityFramework.Model;
using MUnique.OpenMU.PlugIns;
using Npgsql;
using BasicModel = MUnique.OpenMU.Persistence.BasicModel;
using ServerState = MUnique.OpenMU.Interfaces.ServerState;
using DuelConfiguration = MUnique.OpenMU.DataModel.Configuration.DuelConfiguration;
using ExitGate = MUnique.OpenMU.DataModel.Configuration.ExitGate;
using GameConfiguration = MUnique.OpenMU.DataModel.Configuration.GameConfiguration;

/// <summary>Exercises paid operations across GameServer shutdown, a new GameServer host and a PostgreSQL restart.</summary>
[TestFixture]
[NonParallelizable]
public class EconomyPostgreSqlRestartTests
{
    private const byte LetterFee = 60;
    private const byte DuelFee = 50;
    private const string LetterText = "Synthetic SEC-01 letter";

    private readonly Dictionary<IPlayerContext, EconomyAccountContext> _playerStores = new();
    private string _connectionString = string.Empty;

    /// <summary>Runs a single phase of the guarded restart laboratory.</summary>
    [Test]
    public async Task PaidOperationsSurviveRestartAsync()
    {
        var phase = Environment.GetEnvironmentVariable("AETHER_SEC01_ECONOMY_PHASE");
        if (phase is null)
        {
            Assert.Ignore("Run through Run-EconomyRestartLab.ps1.");
        }

        Assert.That(phase, Is.AnyOf("write", "verify"));
        var (directory, bootTime) = await this.GuardAsync().ConfigureAwait(false);
        var witnessPath = Path.Combine(directory, "economy-witness.json");
        if (phase == "write")
        {
            Assert.That(File.Exists(witnessPath), Is.False);
            await this.WriteAsync(witnessPath, bootTime).ConfigureAwait(false);
            return;
        }

        var witness = JsonSerializer.Deserialize<Witness>(await File.ReadAllTextAsync(witnessPath).ConfigureAwait(false))
            ?? throw new InvalidOperationException("Missing restart witness.");
        Assert.That(bootTime, Is.GreaterThan(witness.PostmasterStarted));
        Assert.That(Environment.ProcessId, Is.Not.EqualTo(witness.TestHostPid));
        await this.VerifyRowsAsync(witness).ConfigureAwait(false);

        await using var server = this.CreateGameServer();
        await StartServerAsync(server).ConfigureAwait(false);
        var context = (GameServerContext)server.Context;
        using var sender = await this.EnterAsync(context, "LabWriter").ConfigureAwait(false);
        using var recipient = await this.EnterAsync(context, "LabReader").ConfigureAwait(false);
        await recipient.AddObserverAsync(sender).ConfigureAwait(false);
        await new DuelStartResponseHandlerPlugIn().HandlePacketAsync(recipient, Accept(sender)).ConfigureAwait(false);
        Assert.That((sender.Money, recipient.Money), Is.EqualTo((70, 100)));
        Assert.That(sender.DuelRoom, Is.Null);
        Assert.That(recipient.DuelRoom, Is.Null);
        Assert.That(context.DuelRoomManager.GetRoomByIndex(0), Is.Null);
        await StopServerAsync(server).ConfigureAwait(false);
        await this.VerifyRowsAsync(witness).ConfigureAwait(false);
        TestContext.Progress.WriteLine($"Verify host {Environment.ProcessId}; PostgreSQL restart {bootTime:O}; both paid letters unchanged; balances 70/100 Zen; no outstanding Duel.");
    }

    private async Task<Player> EnterAsync(GameContext context, string name)
    {
        var player = new EconomyPlayer(context);
        try
        {
            var store = this._playerStores[player.PersistenceContext];
            var stored = await store.Set<Character>().Include(character => character.RawInventory)
                .SingleAsync(character => character.Name == name).ConfigureAwait(false);
            var character = PlayerTestHelper.CreateCharacter(context, stored.Id);
            character.Name = name;
            character.Inventory = stored.RawInventory;
            await context.AddPlayerAsync(player).ConfigureAwait(false);
            await PlayerTestHelper.EnterWorldAsync(player, character).ConfigureAwait(false);
            return player;
        }
        catch
        {
            await context.RemovePlayerAsync(player).ConfigureAwait(false);
            player.Dispose();
            throw;
        }
    }

    private static LetterSendRequest ComposeLetter(uint operationId, string subject)
        => new(new byte[LetterSendRequest.GetRequiredSize(LetterText)])
        {
            Receiver = "LabReader",
            LetterId = operationId,
            Title = subject,
            MessageLength = (ushort)LetterText.Length,
            Message = LetterText,
        };

    private static DuelStartResponse Accept(Player requester)
        => new(new byte[DuelStartResponse.Length]) { PlayerId = requester.Id, PlayerName = requester.Name, Response = true };

    private static ItemStorage NewInventory(int balance) => new() { Id = Guid.NewGuid(), Money = balance };

    private EconomyAccountContext CreateContext() => new(this._connectionString);

    private GameServer CreateGameServer()
    {
        var provider = new Mock<IPersistenceContextProvider>(MockBehavior.Strict);
        provider.Setup(p => p.CreateNewPlayerContext(It.IsAny<GameConfiguration>())).Returns(() =>
        {
            var store = this.CreateContext();
            var playerContext = new PlayerContext(store, new RepositoryProvider(NullLoggerFactory.Instance, null, new ContextStack()), NullLogger<PlayerContext>.Instance);
            this._playerStores.Add(playerContext, store);
            return playerContext;
        });
        var configuration = TestGameServers.CreateStartableConfiguration();
        configuration.LetterSendPrice = LetterFee;
        configuration.RecoveryInterval = int.MaxValue;
        var home = new BasicModel.GameMapDefinition { Number = 0, IsActive = true, TerrainData = new byte[ushort.MaxValue + 3] };
        var arena = new BasicModel.GameMapDefinition { Number = 1, IsActive = true, TerrainData = new byte[ushort.MaxValue + 3] };
        configuration.Maps.Add(home);
        configuration.Maps.Add(arena);
        var gate = new ExitGate { Map = arena, X1 = 10, X2 = 10, Y1 = 10, Y2 = 10 };
        var duel = new BasicModel.DuelConfiguration { EntranceFee = DuelFee, MaximumScore = 1 };
        ((DuelConfiguration)duel).DuelAreas.Add(new BasicModel.DuelArea { FirstPlayerGate = gate, SecondPlayerGate = gate });
        configuration.DuelConfiguration = duel;
        var serverConfiguration = new BasicModel.GameServerConfiguration { MaximumPlayers = 4 };
        serverConfiguration.Maps.Add(home);
        serverConfiguration.Maps.Add(arena);
        return TestGameServers.Create(new BasicModel.GameServerDefinition
        {
            ServerID = 1,
            GameConfiguration = configuration,
            ServerConfiguration = serverConfiguration,
        }, provider.Object);
    }

    private static async Task StartServerAsync(GameServer server)
    {
        await server.StartAsync().ConfigureAwait(false);
        Assert.That(server.ServerState, Is.EqualTo(ServerState.Started));
        Assert.That(server.CurrentConnections, Is.Zero);
        TestContext.Progress.WriteLine($"GameServer lifecycle STARTED in host {Environment.ProcessId}; no client listeners configured.");
    }

    private static async Task StopServerAsync(GameServer server)
    {
        Assert.That(server.CurrentConnections, Is.EqualTo(2));
        await server.ShutdownAsync().ConfigureAwait(false);
        Assert.That(server.ServerState, Is.EqualTo(ServerState.Stopped));
        Assert.That(server.CurrentConnections, Is.Zero);
        TestContext.Progress.WriteLine($"GameServer lifecycle STOPPED in host {Environment.ProcessId}; both sessions closed.");
    }

    private async Task<(string Directory, DateTime PostmasterStarted)> GuardAsync()
    {
        var token = Environment.GetEnvironmentVariable("AETHER_SEC01_ECONOMY_TOKEN") ?? string.Empty;
        if (!Regex.IsMatch(token, "\\A[a-f0-9]{32}\\z")
            || !int.TryParse(Environment.GetEnvironmentVariable("AETHER_SEC01_ECONOMY_PORT"), out var port)
            || port is < 49152 or > 65535)
        {
            throw new InvalidOperationException("Expected a fresh nonce and a dynamic loopback port.");
        }

        var directory = Path.GetFullPath(Environment.GetEnvironmentVariable("AETHER_SEC01_ECONOMY_DIR") ?? ".");
        var data = Path.Combine(directory, "data");
        if (Path.GetPathRoot(directory) != "G:\\" || Path.GetFileName(directory) != "sec01-economy-" + token
            || !File.Exists(Path.Combine(data, "PG_VERSION")))
        {
            throw new InvalidOperationException("Expected the runner's disposable G: data directory.");
        }

        var database = "aether_sec01_" + token;
        var role = "sec01_" + token[..12];
        var password = Environment.GetEnvironmentVariable("AETHER_SEC01_ECONOMY_PASSWORD") ?? string.Empty;
        if (!Regex.IsMatch(password, "\\A[a-f0-9]{64}\\z"))
        {
            throw new InvalidOperationException("Expected an ephemeral laboratory credential.");
        }

        this._connectionString = new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1", Port = port, Database = database, Username = role, Password = password,
            Pooling = false, SslMode = SslMode.Disable, Timeout = 5,
        }.ConnectionString;
        await using var connection = new NpgsqlConnection(this._connectionString);
        await connection.OpenAsync().ConfigureAwait(false);
        await using var command = new NpgsqlCommand("""
            SELECT current_database(), current_user, host(inet_server_addr()), inet_server_port(),
                   current_setting('data_directory'), shobj_description(oid, 'pg_database'), pg_postmaster_start_time()
            FROM pg_database WHERE datname=current_database()
            """, connection);
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        if (!await reader.ReadAsync().ConfigureAwait(false) || reader.GetString(0) != database || reader.GetString(1) != role
            || reader.GetString(2) != "127.0.0.1" || reader.GetInt32(3) != port
            || !string.Equals(Path.GetFullPath(reader.GetString(4)), data, StringComparison.OrdinalIgnoreCase)
            || reader.IsDBNull(5) || reader.GetString(5) != "aether-sec01-disposable:" + token)
        {
            throw new InvalidOperationException("SEC-01 SQL guard refused the server-reported identity.");
        }

        TestContext.Progress.WriteLine($"SQL guard PASS: {database} on loopback port {port} with the nonce and data directory verified.");
        return (directory, reader.GetDateTime(6));
    }

    private async Task WriteAsync(string witnessPath, DateTime bootTime)
    {
        await using (var seed = this.CreateContext())
        {
            await seed.Database.ExecuteSqlRawAsync(GrandResetPostgreSqlTest.BuildTestSchema()).ConfigureAwait(false);
            seed.AddRange(
                new Character { Id = Guid.NewGuid(), Name = "LabWriter", CharacterClassId = Guid.NewGuid(), Inventory = NewInventory(240), CreateDate = DateTime.UtcNow },
                new Character { Id = Guid.NewGuid(), Name = "LabReader", CharacterClassId = Guid.NewGuid(), Inventory = NewInventory(150), CreateDate = DateTime.UtcNow });
            await seed.SaveChangesAsync().ConfigureAwait(false);
        }

        await using var server = this.CreateGameServer();
        await StartServerAsync(server).ConfigureAwait(false);
        var context = (GameServerContext)server.Context;
        var writer = await this.FindCharacterAsync("LabWriter").ConfigureAwait(false);
        var reader = await this.FindCharacterAsync("LabReader").ConfigureAwait(false);
        using var sender = await this.EnterAsync(context, writer.Name).ConfigureAwait(false);
        using var recipient = await this.EnterAsync(context, reader.Name).ConfigureAwait(false);
        var letterHandler = new LetterSendHandlerPlugIn();
        var first = ComposeLetter(1, "First letter");
        await letterHandler.HandlePacketAsync(sender, first).ConfigureAwait(false);
        var firstIds = await this.GetLetterIdsAsync(reader.Id).ConfigureAwait(false);
        Assert.That(firstIds, Has.Length.EqualTo(1));
        Assert.That(sender.Money, Is.EqualTo(180));
        await letterHandler.HandlePacketAsync(sender, first).ConfigureAwait(false);
        Assert.That(await this.GetLetterIdsAsync(reader.Id).ConfigureAwait(false), Is.EqualTo(firstIds));
        Assert.That(sender.Money, Is.EqualTo(180));
        await letterHandler.HandlePacketAsync(sender, ComposeLetter(2, "Second letter")).ConfigureAwait(false);
        var letters = await this.GetLetterIdsAsync(reader.Id).ConfigureAwait(false);
        Assert.That(letters, Has.Length.EqualTo(2).And.Contain(firstIds[0]));
        Assert.That(sender.Money, Is.EqualTo(120));

        await sender.AddObserverAsync(recipient).ConfigureAwait(false);
        await recipient.AddObserverAsync(sender).ConfigureAwait(false);
        var request = new DuelStartRequest(new byte[DuelStartRequest.Length]) { PlayerName = recipient.Name, PlayerId = recipient.Id };
        await new DuelStartRequestHandlerPlugIn().HandlePacketAsync(sender, request).ConfigureAwait(false);
        await using var room = sender.DuelRoom ?? throw new InvalidOperationException("Synthetic Duel invitation missing.");
        var responseHandler = new DuelStartResponseHandlerPlugIn();
        var response = Accept(sender);
        await responseHandler.HandlePacketAsync(recipient, response).ConfigureAwait(false);
        Assert.That((sender.Money, recipient.Money), Is.EqualTo((70, 100)));
        Assert.That(room.State, Is.EqualTo(DuelState.DuelAccepted));
        await sender.ClientReadyAfterMapChangeAsync().ConfigureAwait(false);
        await recipient.ClientReadyAfterMapChangeAsync().ConfigureAwait(false);
        Assert.That(await recipient.GetObservingPlayerWithIdAsync(response.PlayerId).ConfigureAwait(false), Is.SameAs(sender));
        await responseHandler.HandlePacketAsync(recipient, response).ConfigureAwait(false);
        Assert.That(context.DuelRoomManager.GetRoomByIndex(0), Is.SameAs(room));
        Assert.That((sender.Money, recipient.Money), Is.EqualTo((70, 100)));
        var beforeShutdownSender = await this.FindCharacterAsync(writer.Name).ConfigureAwait(false);
        var beforeShutdownRecipient = await this.FindCharacterAsync(reader.Name).ConfigureAwait(false);
        Assert.That((beforeShutdownSender.RawInventory.Money, beforeShutdownRecipient.RawInventory.Money), Is.EqualTo((120, 150)));
        await room.DisposeAsync().ConfigureAwait(false);
        await StopServerAsync(server).ConfigureAwait(false);

        var witness = new Witness(writer.Id, reader.Id, letters, bootTime, Environment.ProcessId);
        await this.VerifyRowsAsync(witness).ConfigureAwait(false);
        await using var stream = new FileStream(witnessPath, FileMode.CreateNew, FileAccess.Write);
        await JsonSerializer.SerializeAsync(stream, witness).ConfigureAwait(false);
        TestContext.Progress.WriteLine($"Write host {Environment.ProcessId}; two paid letters (including a new operation), one Duel fee per participant; saved balances 70/100 Zen.");
    }

    private async Task<Character> FindCharacterAsync(string name)
    {
        await using var db = this.CreateContext();
        return await db.Set<Character>().Include(character => character.RawInventory).SingleAsync(character => character.Name == name).ConfigureAwait(false);
    }

    private async Task<Guid[]> GetLetterIdsAsync(Guid receiver)
    {
        await using var db = this.CreateContext();
        return await db.Set<LetterHeader>().Where(letter => letter.ReceiverId == receiver).OrderBy(letter => letter.Id).Select(letter => letter.Id).ToArrayAsync().ConfigureAwait(false);
    }

    private async Task VerifyRowsAsync(Witness witness)
    {
        await using var db = this.CreateContext();
        var sender = await db.Set<Character>().Include(c => c.RawInventory).SingleAsync(c => c.Id == witness.Sender).ConfigureAwait(false);
        var recipient = await db.Set<Character>().Include(c => c.RawInventory).SingleAsync(c => c.Id == witness.Recipient).ConfigureAwait(false);
        Assert.That((sender.RawInventory.Money, recipient.RawInventory.Money), Is.EqualTo((70, 100)));
        var headers = await db.Set<LetterHeader>().Where(letter => letter.ReceiverId == witness.Recipient).ToArrayAsync().ConfigureAwait(false);
        Assert.That(headers.Select(header => header.Id), Is.EquivalentTo(witness.Letters));
        Assert.That(headers.Select(header => header.Subject), Is.EquivalentTo(new[] { "First letter", "Second letter" }));
        var bodies = await db.Set<LetterBody>().Where(body => body.HeaderId.HasValue && witness.Letters.Contains(body.HeaderId.Value)).ToArrayAsync().ConfigureAwait(false);
        Assert.That(bodies.Select(body => body.HeaderId), Is.EquivalentTo(witness.Letters));
        Assert.That(bodies.Select(body => body.Message), Is.All.EqualTo(LetterText));
    }

    private sealed record Witness(Guid Sender, Guid Recipient, Guid[] Letters, DateTime PostmasterStarted, int TestHostPid);

    private sealed class EconomyAccountContext(string connectionString) : AccountContext
    {
        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => optionsBuilder.UseNpgsql(connectionString);
    }

    private sealed class EconomyPlayer(IGameContext context) : Player(context)
    {
        protected override ICustomPlugInContainer<IViewPlugIn> CreateViewPlugInContainer() => new MockViewPlugInContainer();
    }
}

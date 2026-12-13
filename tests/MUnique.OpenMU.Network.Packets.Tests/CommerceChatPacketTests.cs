// <copyright file="CommerceChatPacketTests.cs" company="MUnique">
// Licensed under the MIT License. See LICENSE file in the project root for full license information.
// </copyright>

namespace MUnique.OpenMU.Network.Packets.Tests.ClientToServer;

using System.Text;
using MUnique.OpenMU.Network.Packets.ClientToServer;
using NUnit.Framework;

/// <summary>Checks fixed-width public chat names at the Commerce command boundary.</summary>
[TestFixture]
public class CommerceChatPacketTests
{
    /// <summary>Verifies that a full name field can end immediately before a command.</summary>
    /// <param name="name">The sender name.</param>
    /// <param name="command">The shop catalogue command.</param>
    [TestCase("Four", "/appshop ui")]
    [TestCase("EightABC", "/acshop ui")]
    [TestCase("NineABCDE", "/appshop ui")]
    [TestCase("TenABCDEFG", "/appshop ui")]
    [TestCase("TenABCDEFG", "/acshop ui")]
    public void ShopCommandSurvivesFixedWidthName(string name, string command)
    {
        var buffer = new byte[PublicChatMessageRef.GetRequiredSize(command)];
        var packet = new PublicChatMessageRef(buffer);
        packet.Character = name;
        packet.Message = command;

        Assert.That(buffer[0], Is.EqualTo(0xC1));
        Assert.That(buffer[2], Is.EqualTo(0x00));
        Assert.That(Encoding.UTF8.GetString(buffer, 3, 10).TrimEnd('\0'), Is.EqualTo(name));
        Assert.That(buffer[13], Is.EqualTo((byte)'/'));

        // The server's shared handler decodes public chat using the identical whisper layout.
        WhisperMessage decoded = buffer.AsMemory();
        Assert.That(decoded.ReceiverName, Is.EqualTo(name));
        Assert.That(decoded.Message, Is.EqualTo(command));
    }
}

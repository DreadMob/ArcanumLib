using ArcanumLib.Common;
using NSubstitute;
using Vintagestory.API.Common;
using Vintagestory.API.Server;
using Xunit;

namespace ArcanumLib.Tests.Unit;

/// <summary>Nobody mode: who sees a hidden player as they are, the staff rules and where the setting is stored.</summary>
[Collection("PlayerPrivacy")]
public class PlayerPrivacyTests : IDisposable
{
    public PlayerPrivacyTests()
    {
        PlayerPrivacy.HiddenLookup = null;
        PlayerPrivacy.StaffLookup = null;
        PlayerPrivacy.ResetCache();
    }

    public void Dispose()
    {
        PlayerPrivacy.HiddenLookup = null;
        PlayerPrivacy.StaffLookup = null;
        PlayerPrivacy.ResetCache();
    }

    private static IServerPlayer Player(string uid, bool staff = false, Dictionary<string, string>? custom = null, string role = "suplayer")
    {
        var data = Substitute.For<IServerPlayerData>();
        data.CustomPlayerData.Returns(custom ?? new Dictionary<string, string>());
        data.PlayerUID.Returns(uid);
        data.RoleCode.Returns(role);
        var p = PlayerSubstitute.For<IServerPlayer>();
        p.PlayerUID.Returns(uid);
        p.ServerData.Returns(data);
        p.HasPrivilege(Arg.Any<string>()).Returns(ci => staff && (string)ci[0] == Privilege.kick);
        return p;
    }

    [Theory]
    [InlineData(false, false, false, true)]  // not hidden: everybody sees them
    [InlineData(true, false, false, false)]  // hidden: an ordinary viewer does not
    [InlineData(true, true, false, true)]    // ...but the player sees themselves
    [InlineData(true, false, true, true)]    // ...and staff see everyone
    public void Reveals_Rules(bool hidden, bool self, bool staff, bool expected)
        => Assert.Equal(expected, PlayerPrivacy.Reveals(hidden, self, staff));

    [Fact]
    public void NameFor_SubstitutesUnknown()
    {
        Assert.Equal("Steve", PlayerPrivacy.NameFor("Steve", true, "Неизвестный"));
        Assert.Equal("Неизвестный", PlayerPrivacy.NameFor("Steve", false, "Неизвестный"));
    }

    [Fact]
    public void Staff_IsKickOrControlserver()
    {
        Assert.True(PlayerPrivacy.IsStaffPrivileges(new[] { "chat", "kick" }));
        Assert.True(PlayerPrivacy.IsStaffPrivileges(new[] { "controlserver" }));
        Assert.False(PlayerPrivacy.IsStaffPrivileges(new[] { "chat", "build", "useblock" }));
        Assert.False(PlayerPrivacy.IsStaffPrivileges(null));
        Assert.True(PlayerPrivacy.IsStaff(Player("mod", staff: true)));
        Assert.False(PlayerPrivacy.IsStaff(Player("plain")));
        Assert.False(PlayerPrivacy.IsStaff((IPlayer?)null));
    }

    [Fact]
    public void SetHidden_StoresInPlayerData_AndRaisesEvent()
    {
        var custom = new Dictionary<string, string>();
        var p = Player("u1", custom: custom);
        var sapi = Substitute.For<ICoreServerAPI>();
        var seen = new List<bool>();
        Action<ICoreServerAPI, IServerPlayer, bool> handler = (_, pl, on) => { if (pl == p) seen.Add(on); };
        PlayerPrivacy.HiddenChanged += handler;
        try
        {
            Assert.Equal(PlayerPrivacyResult.Changed, PlayerPrivacy.SetHidden(sapi, p, true));
            Assert.Equal("1", custom[PlayerPrivacy.DataKey]);
            Assert.True(PlayerPrivacy.IsHidden(p));
            Assert.Equal(PlayerPrivacyResult.Unchanged, PlayerPrivacy.SetHidden(sapi, p, true));

            Assert.Equal(PlayerPrivacyResult.Changed, PlayerPrivacy.SetHidden(sapi, p, false));
            Assert.False(custom.ContainsKey(PlayerPrivacy.DataKey));
            Assert.False(PlayerPrivacy.IsHidden(p));
            Assert.Equal(new[] { true, false }, seen);
        }
        finally { PlayerPrivacy.HiddenChanged -= handler; }
    }

    [Fact]
    public void Staff_CannotHideThemselves_AndAreNeverHidden()
    {
        var custom = new Dictionary<string, string>();
        var mod = Player("mod1", staff: true, custom: custom);
        Assert.Equal(PlayerPrivacyResult.RefusedStaff, PlayerPrivacy.SetHidden(Substitute.For<ICoreServerAPI>(), mod, true));
        Assert.False(custom.ContainsKey(PlayerPrivacy.DataKey));

        // Hidden before being promoted: no longer hidden.
        var promoted = Player("mod2", staff: true, custom: new Dictionary<string, string> { [PlayerPrivacy.DataKey] = "1" });
        Assert.False(PlayerPrivacy.IsHidden(promoted));
    }

    [Fact]
    public void OfflinePlayer_IsReadFromServerPlayerData()
    {
        var data = Substitute.For<IServerPlayerData>();
        data.CustomPlayerData.Returns(new Dictionary<string, string> { [PlayerPrivacy.DataKey] = "1" });
        data.RoleCode.Returns("suplayer");
        var role = Substitute.For<IPlayerRole>();
        role.Code.Returns("suplayer");
        role.Privileges.Returns(new List<string> { "chat", "build" });
        var sapi = Substitute.For<ICoreServerAPI>();
        sapi.PlayerData.GetPlayerDataByUid("off1").Returns(data);
        sapi.PlayerData.GetPlayerDataByUid("nobody-knows-me").Returns((IServerPlayerData?)null);
        sapi.Server.Config.Roles.Returns(new List<IPlayerRole> { role });

        Assert.True(PlayerPrivacy.IsHidden(sapi, "off1"));
        Assert.False(PlayerPrivacy.IsHidden(sapi, "nobody-knows-me"));

        // Personal moderation privilege makes the offline player staff: not hidden.
        PlayerPrivacy.ResetCache();
        data.PermaPrivileges.Returns(new HashSet<string> { "kick" });
        Assert.False(PlayerPrivacy.IsHidden(sapi, "off1"));
    }

    [Fact]
    public void CanSee_AndPublicName_FollowViewer()
    {
        PlayerPrivacy.HiddenLookup = uid => uid == "hidden";
        var self = Player("hidden");
        var other = Player("other");
        var mod = Player("mod", staff: true);

        Assert.False(PlayerPrivacy.CanSee(null, other, "hidden"));
        Assert.False(PlayerPrivacy.CanSee(null, null, "hidden"));      // the public (Discord, holograms)
        Assert.True(PlayerPrivacy.CanSee(null, self, "hidden"));
        Assert.True(PlayerPrivacy.CanSee(null, mod, "hidden"));
        Assert.True(PlayerPrivacy.CanSee(null, other, "visible"));

        Assert.Equal("Visible", PlayerPrivacy.PublicName(null, "visible", "Visible"));
        Assert.NotEqual("Hidden", PlayerPrivacy.PublicName(null, "hidden", "Hidden"));
        Assert.Equal("Hidden", PlayerPrivacy.PublicName(null, "hidden", "Hidden", mod));
    }
}

using System;
using System.Collections.Generic;
using System.Linq;
using ArcanumLib.PlayerTransfer.Passport;
using Xunit;

namespace ArcanumLib.Tests.Unit;

/// <summary>World-to-world passports: what the policy decides per category and player, and the file naming rules.</summary>
[Collection("PlayerPassports")]
public class PassportPolicyTests
{
    [Fact]
    public void Defaults_CarryProgress_AndLeaveRecordsLogAndCooldownsBehind()
    {
        var policy = new PassportPolicy();
        Assert.Equal(PassportMode.Merge, policy.ModeFor("achievements", "u1", "Ann"));
        Assert.Equal(PassportMode.Merge, policy.ModeFor("cosmetics", "u1", "Ann"));
        Assert.Equal(PassportMode.Import, policy.ModeFor("moderation", "u1", "Ann"));
        Assert.Equal(PassportMode.Skip, policy.ModeFor("records", "u1", "Ann"));
        Assert.Equal(PassportMode.Skip, policy.ModeFor("activity-log", "u1", "Ann"));
        Assert.Equal(PassportMode.Skip, policy.ModeFor("cooldowns", "u1", "Ann"));
        Assert.Equal(PassportMode.Merge, policy.ModeFor("some-new-mod-category", "u1", "Ann"));
        Assert.True(policy.IsEnabled("u1", "Ann"));
        Assert.Empty(policy.Problems());
    }

    [Fact]
    public void PlayerOverride_ByNameOrUid_WinsOverCommonSetting()
    {
        var policy = new PassportPolicy();
        policy.Players["ann"] = new PassportPlayerPolicy { Categories = { ["runes"] = "skip", ["records"] = "merge" } };
        policy.Players["uid-bob"] = new PassportPlayerPolicy { Enabled = false };

        Assert.Equal(PassportMode.Skip, policy.ModeFor("runes", "u1", "Ann"));
        Assert.Equal(PassportMode.Merge, policy.ModeFor("records", "u1", "Ann"));
        Assert.Equal(PassportMode.Merge, policy.ModeFor("achievements", "u1", "Ann"));   // not overridden: common
        Assert.Equal(PassportMode.Merge, policy.ModeFor("runes", "u2", "Carl"));
        Assert.False(policy.IsEnabled("uid-bob", "Bob"));
        Assert.True(policy.IsEnabled("u1", "Ann"));
    }

    [Theory]
    [InlineData("merge", PassportMode.Merge)]
    [InlineData("IMPORT", PassportMode.Import)]
    [InlineData("replace", PassportMode.Import)]
    [InlineData("skip", PassportMode.Skip)]
    [InlineData(" never ", PassportMode.Skip)]
    public void Modes_Parse(string raw, PassportMode expected)
    {
        Assert.True(PassportPolicy.TryParseMode(raw, out var mode));
        Assert.Equal(expected, mode);
    }

    [Fact]
    public void Typo_IsReported_NotSilentlyMerged()
    {
        var policy = new PassportPolicy();
        policy.Categories["runes"] = "skp";
        policy.Players["ann"] = new PassportPlayerPolicy { Categories = { ["titles"] = "nope" } };
        var problems = policy.Problems().ToList();
        Assert.Equal(2, problems.Count);
        Assert.Contains(problems, p => p.Contains("runes") && p.Contains("skp"));
        Assert.Contains(problems, p => p.Contains("ann") && p.Contains("nope"));
    }

    [Fact]
    public void PolicyFile_RoundTrips_AsReadableJson()
    {
        var policy = new PassportPolicy();
        policy.Players["Ann"] = new PassportPlayerPolicy { Categories = { ["runes"] = "skip" } };
        string json = PassportJson.Write(policy);
        Assert.Contains("\"records\": \"skip\"", json);
        var back = PassportJson.Read<PassportPolicy>(json)!;
        Assert.Equal(PassportMode.Skip, back.ModeFor("runes", "x", "Ann"));
        Assert.Equal(PassportMode.Skip, back.ModeFor("records", "x", "Zed"));
    }

    [Theory]
    [InlineData("abc", "abc.json")]
    [InlineData("a/b+c=", "a_b-c~.json")]
    public void FileName_IsSafe(string uid, string expected) => Assert.Equal(expected, PassportModSystem.FileNameFor(uid));

    [Theory]
    [InlineData("2027-01-15-120000", true)]
    [InlineData("before_wipe", true)]
    [InlineData("../etc", false)]
    [InlineData("a/b", false)]
    [InlineData("live", false)]
    [InlineData("LIVE", false)]
    [InlineData("", false)]
    public void ExportId_RejectsPaths(string id, bool ok) => Assert.Equal(ok, PassportModSystem.IsSafeId(id));

    [Fact]
    public void Category_LongestPrefixWins_ElseProgress()
    {
        PlayerPassports.SetCategory("unit-test:", "achievements");
        PlayerPassports.SetCategory("unit-test:records", "records");
        Assert.Equal("achievements", PlayerPassports.CategoryOf("unit-test:ach"));
        Assert.Equal("records", PlayerPassports.CategoryOf("unit-test:records:boss"));
        Assert.Equal("progress", PlayerPassports.CategoryOf("other:key"));
    }

    [Fact]
    public void BuiltInSectionIds_AreReserved()
    {
        Assert.Throws<ArgumentException>(() =>
            PlayerPassports.Register<Dictionary<string, int>>("entity/achievements", "x", 1, _ => null, (_, _) => { }));
    }
}

using System;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Server;

namespace ArcanumLib.PlayerTransfer.Passport
{
    /// <summary>
    /// <c>/arcanum passport ...</c> (controlserver only):
    /// <list type="bullet">
    /// <item><c>export [player]</c> — old world: writes the passports of everyone who ever joined (or one player).</item>
    /// <item><c>import &lt;exportId&gt; [player|all] [confirm]</c> — new world: without <c>confirm</c> a dry run that changes nothing.</item>
    /// <item><c>status [exportId]</c> — what was imported, who still has to join, what failed.</item>
    /// <item><c>policy</c> — re-reads <c>ModConfig/alegacy-transfer-policy.json</c> and shows the modes.</item>
    /// </list>
    /// </summary>
    public static class PassportCommands
    {
        // Chat interprets angle brackets as VTML and pipes as message separators.
        private const string ImportUsage = "/arcanum passport import EXPORT_ID [player or all] [confirm]";
        private const string Usage = "/arcanum passport export [player]\n" + ImportUsage +
            "\n/arcanum passport status [exportId]\n/arcanum passport policy";

        public static void Register(ICoreServerAPI sapi, PassportModSystem system)
        {
            sapi.ChatCommands.GetOrCreate("arcanum")
                .RequiresPrivilege(Privilege.controlserver)
                .BeginSubCommand("passport")
                    .WithDescription("World-to-world progress transfer.\n" + Usage)
                    .RequiresPrivilege(Privilege.controlserver)
                    .WithArgs(
                        sapi.ChatCommands.Parsers.OptionalWord("action"),
                        sapi.ChatCommands.Parsers.OptionalWord("arg1"),
                        sapi.ChatCommands.Parsers.OptionalWord("arg2"),
                        sapi.ChatCommands.Parsers.OptionalWord("arg3"))
                    .HandleWith(args => Handle(sapi, system, args))
                .EndSubCommand();
        }

        private static TextCommandResult Handle(ICoreServerAPI sapi, PassportModSystem system, TextCommandCallingArgs args)
        {
            string action = (args[0] as string ?? "").ToLowerInvariant();
            string? a1 = args[1] as string, a2 = args[2] as string, a3 = args[3] as string;
            try
            {
                switch (action)
                {
                    case "export":
                    {
                        string? uid = null;
                        if (!string.IsNullOrWhiteSpace(a1))
                        {
                            if (!PlayerTransferCommands.TryResolve(sapi, a1!, out uid, out _))
                                return TextCommandResult.Error($"Player '{a1}' has never joined this server.");
                        }
                        return Result(system.Export(uid));
                    }

                    case "import":
                    {
                        if (string.IsNullOrWhiteSpace(a1)) return TextCommandResult.Error(ImportUsage);
                        bool confirm = string.Equals(a2, "confirm", StringComparison.OrdinalIgnoreCase) || string.Equals(a3, "confirm", StringComparison.OrdinalIgnoreCase);
                        string? who = string.Equals(a2, "confirm", StringComparison.OrdinalIgnoreCase) || string.Equals(a2, "all", StringComparison.OrdinalIgnoreCase) ? null : a2;
                        string? uid = null;
                        if (who != null && !PlayerTransferCommands.TryResolve(sapi, who, out uid, out _))
                            uid = who;   // a player of the old world who has not joined the new one yet: match by uid in the export
                        system.ReloadPolicy();
                        var report = system.Import(a1!, uid, confirm);
                        if (!confirm && report.Errors.Count == 0)
                            report.Add($"Dry run, nothing changed. Sections in 'skip' are not carried over; server-side data in those categories is erased on import. Run: /arcanum passport import {a1}{(who != null ? " " + who : "")} confirm");
                        return Result(report);
                    }

                    case "status":
                        return Result(system.Status(a1));

                    case "policy":
                    {
                        var policy = system.ReloadPolicy();
                        if (system.PolicyError != null) return TextCommandResult.Error(system.PolicyError);
                        var lines = policy.Categories.OrderBy(kv => kv.Key).Select(kv => $"  {kv.Key}: {kv.Value}").ToList();
                        lines.Add($"  WriteLiveCopies = {policy.WriteLiveCopies}");
                        lines.AddRange(policy.Players.Select(p => $"  player {p.Key}: " + (p.Value.Enabled ? string.Join(", ", p.Value.Categories.Select(c => $"{c.Key}={c.Value}")) : "left out")));
                        lines.AddRange(policy.Problems().Select(p => "  PROBLEM " + p));
                        return TextCommandResult.Success($"ModConfig/{PassportPolicy.FileName}:\n" + string.Join("\n", lines));
                    }

                    case "":
                    case "help":
                        return TextCommandResult.Success(Usage);
                    default:
                        return TextCommandResult.Error(Usage);
                }
            }
            catch (Exception ex)
            {
                sapi.Logger.Error("[Passport] /arcanum passport {0} failed: {1}", action, ex);
                return TextCommandResult.Error("Failed: " + ex.Message);
            }
        }

        private static TextCommandResult Result(PassportReport report)
            => report.Errors.Count > 0 && report.Players == 0
                ? TextCommandResult.Error(report.ToString())
                : TextCommandResult.Success(report.ToString());
    }
}

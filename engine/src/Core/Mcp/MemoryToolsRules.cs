using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Microsoft.Extensions.DependencyInjection;

namespace Knowledge.Mcp;

// set_project_rules (migration 132; docs/dev/grill.md, Who may change a charter): the two switches a grill sets on its
// owner's go, a project's ship rule (its lead may merge and deploy without asking) and its leads' permission mode, on the
// T3 that keeps the project's rules. Only a login marked as speaking for its person sets them (rhythm token mark); any other
// AI client's login is refused both (forbidden), and the database refuses it too. Made only with memory.grill on beside
// memory.tools (MemorySettings.GrillOn), as the grill tool is.
public sealed partial class MemoryTools
{
    public const string ProjectRulesTool = "set_project_rules";

    // Whether set_project_rules answers a call: memory.grill and memory.tools both on in the same settings.
    public static bool GrillOn(IServiceProvider? services) =>
        (services?.GetService<RhythmConfig>() ?? (RhythmConfig.Loaded ? RhythmConfig.Current : null)) is { } config && MemorySettings.GrillOn(config);

    [McpServerTool(Name = ProjectRulesTool, ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    public Task<CallToolResult> SetProjectRules(IServiceProvider services,
        [Description("The project's slug, from list_projects.")] string project,
        [Description("true: its lead may merge and deploy without asking; false: the person merges and deploys, and its lead asks.")] bool? ship = null,
        [Description("The permission mode its leads run with: approval-required, auto-accept-edits, auto or full-access.")] string? mode = null,
        CancellationToken cancellationToken = default) =>
        Run(services, ProjectRulesTool, async (principal, store) =>
        {
            if (!GrillOn(services)) throw new MemoryRefused("off", "set_project_rules is off in this install (memory.grill)");
            var set = mode?.Trim();
            var (id, slug, rules) = await Connectors.AgentTeam.ChatRules(store.Source, principal, project.Trim(), ship, set is { Length: > 0 } ? set : null,
                AdminAudit.Client(ClientName(services)), cancellationToken);
            var on = (bool?)rules["ship"] == true;
            var now = (string?)rules["mode"];
            var said = new List<string>();
            if (ship is not null) said.Add(on ? $"{slug}: its lead may now merge and deploy without asking." : $"{slug}: the person merges and deploys; its lead asks.");
            if (set is { Length: > 0 }) said.Add($"{slug}: its leads run with the permission mode {now}.");
            said.Add("The person's Projects page shows it, and they can change it there. Tell them what you set.");
            return new MemoryToolRules(true, new(id, slug, null, false), on, now, string.Join(" ", said));
        });
}

// set_project_rules's answer: the project, its ship rule and its leads' permission mode as they are now (mode null: the
// T3's own default), and what changed in words.
public sealed record MemoryToolRules(bool Ok, MemoryToolProject Project, bool Ship, string? Mode, string Message);

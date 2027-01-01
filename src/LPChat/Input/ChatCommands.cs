// Copyright (c) 2026 LPChat. AGPL-3.0-only with two additional terms, see LICENSE.
using System;
using System.Collections.Generic;
using Dalamud.Game.Command;
using Dalamud.Plugin.Services;

namespace LPChat;

/// <summary>
/// /lpchat and /lpc, which do the same. In Dalamud a command belongs to whoever asked for it first, and another plugin
/// can have /lpc already. Then it stays theirs, and only the log says so. At the end we give back what we got, and
/// nothing else.
/// </summary>
internal sealed class ChatCommands : IDisposable
{
    public const string Long = "/lpchat";
    public const string Short = "/lpc";

    private readonly ICommandManager all;
    private readonly List<string> ours = [];

    /// <summary>Run: told what follows the command. Help: what Dalamud's list says about it.</summary>
    public ChatCommands(ICommandManager all, IPluginLog log, Action<string> run, string help)
    {
        this.all = all;
        foreach (var (command, says) in new[] { (Long, help), (Short, $"The same as {Long}.") })
        {
            if (
                all.AddHandler(
                    command,
                    new CommandInfo((_, words) => run(words)) { HelpMessage = says, DisplayOrder = ours.Count }
                )
            )
                ours.Add(command);
            else
                log.Information($"{command} belongs to another plugin, so it isn't ours.");
        }
    }

    public bool HasShort => ours.Contains(Short);

    public void Dispose()
    {
        foreach (var command in ours)
            all.RemoveHandler(command);
        ours.Clear();
    }
}

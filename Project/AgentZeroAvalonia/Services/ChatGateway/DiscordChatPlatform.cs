using System.Text;
using Agent.Common;
using Agent.Common.Chat;
using Discord;
using Discord.Net;
using Discord.WebSocket;

namespace AgentZeroAvalonia.Services.ChatGateway;

/// <summary>
/// Discord as an <see cref="IChatPlatform"/> (Discord.Net). One outbound WebSocket to Discord's gateway —
/// nothing listens on this machine. Registers the <c>/az</c> command in the configured server only, and
/// answers nothing from any other server. Event handlers run off the gateway task: an interaction must be
/// answered within three seconds, and a slow handler on that task would stall every other event.
/// </summary>
internal sealed class DiscordChatPlatform : IChatPlatform
{
    /// <summary>
    /// What the bot needs in the lobby: view, send, send in threads, create public threads, embed links,
    /// attach files, read history, add reactions (the 👀 / ✅ on a message), use application commands.
    /// </summary>
    public const ulong InvitePermissions =
        (1UL << 10) | (1UL << 11) | (1UL << 38) | (1UL << 35) | (1UL << 14) | (1UL << 15) | (1UL << 16) | (1UL << 6) | (1UL << 31);

    private readonly ChatGatewaySettings _settings;
    private DiscordSocketClient? _client;
    private ChatConnection _connection = ChatConnection.Disconnected;

    public DiscordChatPlatform(ChatGatewaySettings settings) => _settings = settings;

    public string Name => "discord";
    public ChatConnection Connection => _connection;
    public string? LastError { get; private set; }

    /// <summary>The bot's application id once connected — what its invite link is made from.</summary>
    public ulong? ApplicationId { get; private set; }

    public event Action<ChatConnection>? ConnectionChanged;
    public event Func<ChatCommand, Task>? CommandReceived;
    public event Func<ChatAction, Task>? ActionReceived;
    public event Func<ChatInbound, Task>? MessageReceived;

    private ulong Guild => ulong.Parse(_settings.GuildId.Trim());
    private ulong Owner => ulong.Parse(_settings.OwnerUserId.Trim());

    public static string InviteUrl(ulong applicationId)
        => $"https://discord.com/oauth2/authorize?client_id={applicationId}&scope=bot%20applications.commands&permissions={InvitePermissions}";

    public async Task ConnectAsync(CancellationToken ct)
    {
        if (_client is not null) return;
        LastError = null;
        Set(ChatConnection.Connecting);
        var client = new DiscordSocketClient(new DiscordSocketConfig
        {
            // Message Content is privileged: it is what lets the bot read text typed in a thread (D2).
            GatewayIntents = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.MessageContent,
            LogLevel = LogSeverity.Info,
        });
        client.Log += OnLog;
        client.Ready += OnReadyAsync;
        client.Disconnected += OnDisconnected;
        client.Connected += () => { Set(ChatConnection.Connected); return Task.CompletedTask; };
        client.SlashCommandExecuted += command => Background(() => OnSlashAsync(command));
        client.SelectMenuExecuted += component => Background(() => OnComponentAsync(component));
        client.ButtonExecuted += component => Background(() => OnComponentAsync(component));
        client.MessageReceived += message => Background(() => OnMessageAsync(message));
        _client = client;
        try
        {
            await client.LoginAsync(TokenType.Bot, _settings.BotToken.Trim());
            await client.StartAsync();
        }
        catch (HttpException ex) when (ex.HttpCode == System.Net.HttpStatusCode.Unauthorized)
        {
            await FailAsync("Discord rejected the bot token — copy it again from the Developer Portal (Bot → Reset Token).");
        }
        catch (Exception ex)
        {
            await FailAsync("Could not connect to Discord: " + ex.Message);
        }
    }

    public async Task DisconnectAsync()
    {
        var client = _client;
        _client = null;
        if (client is null) return;
        try
        {
            await client.StopAsync();
            await client.LogoutAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Log($"[Discord] stop: {ex.Message}");
        }
        // Hermes' measured trap: an old client left alive keeps raising events — every reply twice.
        await client.DisposeAsync();
        if (_connection != ChatConnection.Failed) Set(ChatConnection.Disconnected);
    }

    public async ValueTask DisposeAsync() => await DisconnectAsync();

    public string LinkTo(string channelId) => $"<#{channelId}>";

    public async Task ReactAsync(string channelId, string messageId, string emoji, bool add)
    {
        if (_client is null || !ulong.TryParse(channelId, out var cid) || !ulong.TryParse(messageId, out var mid)) return;
        try
        {
            var channel = _client.GetChannel(cid) as IMessageChannel ?? await _client.Rest.GetChannelAsync(cid) as IMessageChannel;
            if (channel is null || await channel.GetMessageAsync(mid) is not { } message) return;
            if (add) await message.AddReactionAsync(new Emoji(emoji));
            else await message.RemoveReactionAsync(new Emoji(emoji), _client.CurrentUser);
        }
        catch (Exception ex)
        {
            // Most often the bot was invited before it asked for Add Reactions; the answer arrives regardless.
            AppLogger.Log($"[Discord] reaction failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    public async Task TypingAsync(string channelId)
    {
        if (_client is null || !ulong.TryParse(channelId, out var cid)) return;
        try
        {
            if ((_client.GetChannel(cid) as IMessageChannel ?? await _client.Rest.GetChannelAsync(cid) as IMessageChannel) is { } channel)
                await channel.TriggerTypingAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Log($"[Discord] typing failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    public async Task<bool> SendAsync(string channelId, ChatOutMessage message)
    {
        if (_client is null || !ulong.TryParse(channelId, out var id)) return false;
        try
        {
            var channel = _client.GetChannel(id) as IMessageChannel
                          ?? await _client.Rest.GetChannelAsync(id) as IMessageChannel;
            if (channel is null) return false;
            var (text, mentions) = Text(message);
            var components = Components(message);
            if (message.File is { } file)
            {
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(file.Text));
                await channel.SendFileAsync(new FileAttachment(stream, file.Name), text,
                    allowedMentions: mentions, components: components);
            }
            else
            {
                await channel.SendMessageAsync(text, allowedMentions: mentions, components: components);
            }
            return true;
        }
        catch (HttpException ex) when (ex.HttpCode is System.Net.HttpStatusCode.NotFound
                                         || ex.DiscordCode is DiscordErrorCode.UnknownChannel)
        {
            return false;
        }
        catch (Exception ex)
        {
            // Not "gone" — a rate limit or a network blip. Logged; the binding stays.
            AppLogger.Log($"[Discord] send to {channelId} failed: {ex.GetType().Name}: {ex.Message}");
            return true;
        }
    }

    public async Task<string?> CreateThreadAsync(string parentChannelId, string name)
    {
        if (_client is null || !ulong.TryParse(parentChannelId, out var id)) return null;
        try
        {
            if (_client.GetChannel(id) is not SocketTextChannel parent) return null;
            var thread = await parent.CreateThreadAsync(name, ThreadType.PublicThread, ThreadArchiveDuration.OneDay);
            return thread.Id.ToString();
        }
        catch (Exception ex)
        {
            AppLogger.Log($"[Discord] thread create failed: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    // ── gateway events ──

    private async Task OnReadyAsync()
    {
        if (_client is null) return;
        ApplicationId = _client.CurrentUser?.Id;
        var guild = _client.GetGuild(Guild);
        if (guild is null)
        {
            // Name the servers it IS in: the usual slip is the Application ID pasted as the server id
            // (measured on the first setup — both are long numbers on the same Portal page).
            var inServers = _client.Guilds.Select(g => $"{g.Name} ({g.Id})").ToList();
            var slip = ApplicationId is { } app && app == Guild ? " The server id you entered is the bot's own Application ID." : "";
            LastError = inServers.Count == 0
                ? $"The bot is not in any server yet — open the invite link on this page and add it.{slip}"
                : $"The bot is not in server {Guild}.{slip} It is in: {string.Join(", ", inServers)} — put that number in Server id.";
            AppLogger.Log($"[Discord] ready, but not a member of the configured server | member of {inServers.Count}: {string.Join(", ", _client.Guilds.Select(g => g.Id))}{(slip.Length > 0 ? " | server id = application id" : "")}");
            Set(ChatConnection.Connected);
            return;
        }
        try
        {
            var az = new SlashCommandBuilder().WithName("az").WithDescription("AgentZero terminals")
                .AddOption(new SlashCommandOptionBuilder().WithName("ws").WithDescription("List the workspaces and terminals")
                    .WithType(ApplicationCommandOptionType.SubCommand))
                .AddOption(new SlashCommandOptionBuilder().WithName("screen").WithDescription("This thread's terminal screen")
                    .WithType(ApplicationCommandOptionType.SubCommand));
            await guild.CreateApplicationCommandAsync(az.Build());
            LastError = null;
            AppLogger.Log($"[Discord] ready in '{guild.Name}', /az registered");
        }
        catch (Exception ex)
        {
            LastError = "Connected, but /az could not be registered: " + ex.Message;
            AppLogger.Log("[Discord] " + LastError);
        }
        Set(ChatConnection.Connected);
    }

    private Task OnDisconnected(Exception ex)
    {
        if (_client is null) return Task.CompletedTask; // our own stop
        if (ex is Discord.Net.WebSocketClosedException { CloseCode: 4014 } || ex.InnerException is Discord.Net.WebSocketClosedException { CloseCode: 4014 })
        {
            // A privileged intent the bot was not given: Discord keeps closing until the box is ticked.
            LastError = "Turn on MESSAGE CONTENT INTENT for this bot (Developer Portal → Bot → Privileged Gateway Intents), then Save again.";
            _ = FailAsync(LastError);
            return Task.CompletedTask;
        }
        if (ex is Discord.Net.WebSocketClosedException { CloseCode: 4004 })
        {
            _ = FailAsync("Discord rejected the bot token — copy it again from the Developer Portal.");
            return Task.CompletedTask;
        }
        Set(ChatConnection.Connecting); // Discord.Net reconnects on its own
        return Task.CompletedTask;
    }

    private async Task OnSlashAsync(SocketSlashCommand command)
    {
        if (command.GuildId != Guild || command.ChannelId is not { } channel) return;
        var name = command.Data.Options.FirstOrDefault()?.Name ?? command.Data.Name;
        if (CommandReceived is { } handler)
            await handler(new ChatCommand(name, command.User.Id.ToString(), channel.ToString(), new Reply(command, Owner)));
    }

    private async Task OnComponentAsync(SocketMessageComponent component)
    {
        if (component.GuildId != Guild || component.ChannelId is not { } channel) return;
        if (ActionReceived is { } handler)
            await handler(new ChatAction(component.Data.CustomId, component.Data.Values?.ToList() ?? [],
                component.User.Id.ToString(), channel.ToString(), new Reply(component, Owner)));
    }

    private async Task OnMessageAsync(SocketMessage message)
    {
        if (message.Channel is not SocketGuildChannel { } guildChannel || guildChannel.Guild.Id != Guild) return;
        if (MessageReceived is { } handler)
            await handler(new ChatInbound(message.Author.Id.ToString(), message.Channel.Id.ToString(), message.Content,
                message.Author.IsBot, message.Id.ToString()));
    }

    private static Task OnLog(LogMessage log)
    {
        // Discord.Net's own lines: state only, never message bodies (it does not log those at Info).
        if (log.Severity <= LogSeverity.Info)
            AppLogger.Log($"[Discord] {log.Severity}: {log.Source}: {log.Message}{(log.Exception is null ? "" : " — " + log.Exception.Message)}");
        return Task.CompletedTask;
    }

    // ── helpers ──

    private (string Text, AllowedMentions Mentions) Text(ChatOutMessage message)
        => message.MentionOwner
            ? ($"<@{Owner}> {message.Text}", new AllowedMentions { UserIds = [Owner] })
            : (message.Text, AllowedMentions.None);

    internal static MessageComponent? Components(ChatOutMessage message)
    {
        if (message.Selects.Count == 0 && message.Buttons.Count == 0) return null;
        var builder = new ComponentBuilder();
        var row = 0;
        foreach (var select in message.Selects.Take(4))
        {
            var menu = new SelectMenuBuilder().WithCustomId(select.Id).WithPlaceholder(select.Placeholder)
                .WithMinValues(1).WithMaxValues(1);
            foreach (var option in select.Options.Take(25))
                menu.AddOption(option.Label, option.Value, option.Description);
            builder.WithSelectMenu(menu, row++);
        }
        // Each ChatButton.Row is a line of its own, after the lists; five a line, five lines a message.
        foreach (var line in message.Buttons.GroupBy(b => b.Row).OrderBy(g => g.Key))
        {
            if (row > 4) break;
            foreach (var button in line.Take(5))
                builder.WithButton(button.Label, button.Id, button.Style switch
                {
                    ChatButtonStyle.Primary => ButtonStyle.Primary,
                    ChatButtonStyle.Success => ButtonStyle.Success,
                    ChatButtonStyle.Danger => ButtonStyle.Danger,
                    _ => ButtonStyle.Secondary,
                }, row: row);
            row++;
        }
        return builder.Build();
    }

    private void Set(ChatConnection connection)
    {
        if (_connection == connection) return;
        _connection = connection;
        ConnectionChanged?.Invoke(connection);
    }

    private async Task FailAsync(string error)
    {
        LastError = error;
        AppLogger.Log("[Discord] " + error);
        Set(ChatConnection.Failed);
        var client = _client;
        _client = null;
        if (client is null) return;
        try { await client.StopAsync(); } catch { }
        await client.DisposeAsync();
    }

    private static Task Background(Func<Task> work)
    {
        _ = Task.Run(async () =>
        {
            try { await work(); }
            catch (Exception ex) { AppLogger.Log($"[Discord] handler failed: {ex.GetType().Name}: {ex.Message}"); }
        });
        return Task.CompletedTask;
    }

    /// <summary>An interaction's answer: the first reply responds, the ones after a defer follow up.</summary>
    private sealed class Reply(SocketInteraction interaction, ulong owner) : IChatReply
    {
        private bool _deferred;

        public async Task DeferAsync(bool ephemeral)
        {
            if (_deferred || interaction.HasResponded) return;
            await interaction.DeferAsync(ephemeral);
            _deferred = true;
        }

        public async Task RespondAsync(ChatOutMessage message, bool ephemeral)
        {
            var text = message.MentionOwner ? $"<@{owner}> {message.Text}" : message.Text;
            var mentions = message.MentionOwner ? new AllowedMentions { UserIds = [owner] } : AllowedMentions.None;
            var components = Components(message);
            if (message.File is { } file)
            {
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(file.Text));
                var attachment = new FileAttachment(stream, file.Name);
                if (_deferred || interaction.HasResponded)
                    await interaction.FollowupWithFileAsync(attachment, text, ephemeral: ephemeral, allowedMentions: mentions, components: components);
                else
                    await interaction.RespondWithFileAsync(attachment, text, ephemeral: ephemeral, allowedMentions: mentions, components: components);
                return;
            }
            if (_deferred || interaction.HasResponded)
                await interaction.FollowupAsync(text, ephemeral: ephemeral, allowedMentions: mentions, components: components);
            else
                await interaction.RespondAsync(text, ephemeral: ephemeral, allowedMentions: mentions, components: components);
        }

        public async Task UpdateAsync(ChatOutMessage message)
        {
            var text = message.MentionOwner ? $"<@{owner}> {message.Text}" : message.Text;
            var mentions = message.MentionOwner ? new AllowedMentions { UserIds = [owner] } : AllowedMentions.None;
            var components = Components(message);
            void Edit(MessageProperties p)
            {
                p.Content = text;
                p.Components = components;
                p.AllowedMentions = mentions;
                p.Attachments = new List<FileAttachment>(); // a file on the old snapshot would describe an old screen
            }
            // A button's own message: answered in place, or (after a deferred update) edited as the original response.
            if (interaction is SocketMessageComponent component && !_deferred && !component.HasResponded)
                await component.UpdateAsync(Edit);
            else
                await interaction.ModifyOriginalResponseAsync(Edit);
        }
    }
}

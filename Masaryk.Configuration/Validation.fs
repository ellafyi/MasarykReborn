/// The server a configuration is checked against, and the checks that need it.
module Masaryk.Configuration.Validation

open System.Threading.Tasks
open Discord

type ChannelKind =
    | Text
    | Voice
    | Forum
    | Category
    | Thread
    | Other

type ServerChannel =
    {
        Id: uint64
        Name: string
        Kind: ChannelKind
        CategoryId: uint64 option
        Position: int
    }

type ServerRole =
    {
        Id: uint64
        Name: string
        Position: int
        IsEveryone: bool
        /// Bot, booster and integration roles. Nobody can give them out.
        IsManaged: bool
        IsAdministrator: bool
    }

type ServerEmoji =
    {
        Id: uint64
        Name: string
        Animated: bool
    }

type Server =
    {
        Channels: ServerChannel list
        Roles: ServerRole list
        Emoji: ServerEmoji list
        /// The bot's highest role position. It can only give out roles below it.
        BotPosition: int
    }

let private kind (channel: IGuildChannel) =
    match channel with
    | :? ICategoryChannel -> Category
    | :? IThreadChannel -> Thread
    | :? IVoiceChannel -> Voice
    | :? IForumChannel -> Forum
    | :? ITextChannel -> Text
    | _ -> Other

let private serverChannel (channel: IGuildChannel) =
    {
        Id = channel.Id
        Name = channel.Name
        Kind = kind channel
        CategoryId =
            match channel with
            | :? INestedChannel as nested when nested.CategoryId.HasValue -> Some nested.CategoryId.Value
            | _ -> None
        Position = channel.Position
    }

/// Works on the bot's cached guild and on one fetched through Discord's API.
let ofGuild (guild: IGuild) : Task<Server> =
    task {
        let! channels = guild.GetChannelsAsync()
        let! threads = guild.GetThreadChannelsAsync()
        let! bot = guild.GetCurrentUserAsync()

        return
            {
                Channels =
                    Seq.append channels (Seq.cast<IGuildChannel> threads)
                    |> Seq.distinctBy _.Id
                    |> Seq.map serverChannel
                    |> List.ofSeq
                Roles =
                    [
                        for role in guild.Roles ->
                            {
                                Id = role.Id
                                Name = role.Name
                                Position = role.Position
                                IsEveryone = role.Id = guild.Id
                                IsManaged = role.IsManaged
                                IsAdministrator = role.Permissions.Administrator
                            }
                    ]
                Emoji =
                    [
                        for emote in guild.Emotes ->
                            {
                                Id = emote.Id
                                Name = emote.Name
                                Animated = emote.Animated
                            }
                    ]
                BotPosition = bot.Hierarchy
            }
    }

/// A Unicode emoji, or a custom one as `<:name:id>`.
let emote (text: string) : IEmote option =
    match Emote.TryParse text with
    | true, custom -> Some(custom :> IEmote)
    | _ ->
        match Emoji.TryParse text with
        | true, emoji -> Some(emoji :> IEmote)
        | _ -> None

/// Settings that point at missing or unusable channels, roles and emoji.
let problems (server: Server) (configuration: Configuration) : string list =
    let channel id =
        server.Channels |> List.tryFind (fun c -> c.Id = id)

    let exists id = (channel id).IsSome

    let isText id =
        channel id |> Option.exists (fun c -> c.Kind = Text)

    let role id =
        server.Roles |> List.tryFind (fun r -> r.Id = id)

    [
        match configuration.LogChannel with
        | Some id when not (isText id) -> $"logChannel: there's no text channel {id} on this server"
        | _ -> ()

        for board in configuration.Boards do
            if not (exists board.Target) then
                $"starboard '{board.Name}' target: there's no channel {board.Target} on this server"

            for id in board.Channels do
                if not (exists id) then
                    $"starboard '{board.Name}' channels: there's no channel {id} on this server"

        match configuration.Lockout with
        | Some lockout ->
            match role lockout.RoleId with
            | None -> $"lockout role: there's no role {lockout.RoleId} on this server"
            | Some role when role.IsEveryone || role.IsManaged ->
                "lockout role: @everyone and bot or booster roles can't be given out"
            | Some role when role.IsAdministrator -> "lockout role: it must not have the Administrator permission"
            | _ -> ()

            if not (isText lockout.ChannelId) then
                $"lockout channel: there's no text channel {lockout.ChannelId} on this server"
        | None -> ()

        match configuration.Courses.InterestChannel with
        | Some id when not (isText id) -> $"courses interestChannel: there's no text channel {id} on this server"
        | _ -> ()

        match configuration.Courses.ShowAllRole with
        | Some id when (role id).IsNone -> $"courses showAllRole: there's no role {id} on this server"
        | _ -> ()

        match configuration.RoleMenus with
        | Some settings ->
            if not (isText settings.ChannelId) then
                $"roleMenus channel: there's no text channel {settings.ChannelId} on this server"

            for menu in settings.Menus do
                for choice in menu.Choices do
                    let where = $"roleMenus '{menu.Title}' {choice.Emoji}"

                    match emote choice.Emoji with
                    | None -> $"{where}: isn't an emoji"
                    | Some(:? Emote as custom) when server.Emoji |> List.forall (fun e -> e.Id <> custom.Id) ->
                        $"{where}: custom emoji must be from this server"
                    | _ -> ()

                    match role choice.Role with
                    | None -> $"{where}: there's no role {choice.Role} on this server"
                    | Some role when role.IsEveryone || role.IsManaged ->
                        $"{where}: @everyone and bot or booster roles can't be given out"
                    | Some role when role.IsAdministrator -> $"{where}: the role must not have Administrator"
                    | Some role when role.Position >= server.BotPosition ->
                        $"{where}: the role isn't below my own role, so I can't give it out"
                    | _ -> ()
        | None -> ()
    ]

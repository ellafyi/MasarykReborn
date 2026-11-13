/// Roles picked by reacting to the bot's menu messages.
module Masaryk.Core.Services.RoleMenus.Feature

open System
open System.Threading.Tasks
open Discord
open Discord.WebSocket
open Masaryk.Configuration
open Masaryk.Core
open Masaryk.Core.Services.Shared
open Masaryk.Postgres

type private Reaction =
    {
        MessageId: uint64
        UserId: uint64
        Emote: IEmote
        Added: bool
    }

let private handle
    (client: DiscordSocketClient)
    (guildId: uint64)
    (message: IUserMessage, menu: RoleMenu)
    (reaction: Reaction)
    : Task =
    task {
        if reaction.UserId <> client.CurrentUser.Id then
            // The cached roles lag behind the bot's own changes.
            match! client.Rest.GetGuildUserAsync(guildId, reaction.UserId) with
            | null -> ()
            | user when user.IsBot -> ()
            | user ->
                match Menus.choice menu reaction.Emote, reaction.Added with
                | Some choice, true -> do! Menus.give message menu user choice
                | Some choice, false -> do! Menus.take user choice
                | None, true -> do! message.RemoveReactionAsync(reaction.Emote, user.Id)
                | None, false -> ()
    }

let start: Feature =
    fun context ->
        let client = context.Client
        let lockouts = LockoutRepository(context.Database)
        // Settings the posted menus match, and the menus by message ID.
        let posted: RoleMenuSettings option ref = ref None
        let messages: Map<uint64, IUserMessage * RoleMenu> ref = ref Map.empty

        let worker =
            Worker.start
                (fun (reaction: Reaction) -> $"Role menu reaction by {reaction.UserId} on {reaction.MessageId}")
                (fun reaction ->
                    match messages.Value.TryFind reaction.MessageId with
                    | Some menu -> handle client context.GuildId menu reaction
                    | None -> Task.CompletedTask)

        let queue (added: bool) =
            Func<Cacheable<IUserMessage, uint64>, Cacheable<IMessageChannel, uint64>, SocketReaction, Task>
                (fun _ _ reaction ->
                    if messages.Value.ContainsKey reaction.MessageId then
                        worker.Post
                            {
                                MessageId = reaction.MessageId
                                UserId = reaction.UserId
                                Emote = reaction.Emote
                                Added = added
                            }

                    Task.CompletedTask)

        client.add_ReactionAdded (queue true)
        client.add_ReactionRemoved (queue false)

        // A new session may have missed reactions.
        client.add_Ready (fun () ->
            posted.Value <- None
            Task.CompletedTask)

        let sync (guild: SocketGuild) (settings: RoleMenuSettings) : Task =
            task {
                match guild.GetTextChannel settings.ChannelId with
                | null -> eprintfn $"Role menus: there's no text channel {settings.ChannelId}."
                | channel ->
                    let! menus = Menus.post client channel settings.Menus

                    messages.Value <-
                        menus
                        |> List.map (fun (message, menu) -> message.Id, (message, menu))
                        |> Map.ofList

                    // Locked-out members get their roles back when the lockout ends.
                    let! active = lockouts.Active()
                    let skip = active |> List.map _.UserId |> Set.ofList
                    let mutable given = 0

                    for message, menu in menus do
                        let! count = Menus.catchUp guild skip message menu
                        given <- given + count

                    if given > 0 then
                        printfn $"Role menus: gave roles to {given} members who reacted while I wasn't listening."
            }

        task {
            let mutable last = ""

            while true do
                let guild = client.GetGuild context.GuildId
                let wanted = context.Configuration.Current.RoleMenus

                if
                    client.ConnectionState = ConnectionState.Connected
                    && not (isNull guild)
                    && guild.HasAllMembers
                    && wanted <> posted.Value
                then
                    try
                        match wanted with
                        | Some settings -> do! sync guild settings
                        | None -> messages.Value <- Map.empty

                        posted.Value <- wanted
                        last <- ""
                    with error ->
                        // The next pass retries. Each problem is logged once.
                        if error.Message <> last then
                            eprintfn $"Role menus: {error.Message}"
                            last <- error.Message

                do! Task.Delay(TimeSpan.FromSeconds 30.0)
        }
        |> ignore

        Task.FromResult []

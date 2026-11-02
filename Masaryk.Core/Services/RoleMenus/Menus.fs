/// Posting role menus and changing roles for reactions.
module Masaryk.Core.Services.RoleMenus.Menus

open System
open System.Collections.Generic
open System.Threading.Tasks
open Discord
open Discord.WebSocket
open Masaryk.Configuration
open Masaryk.Core.Services.Shared

/// The emoji, if Discord accepts it.
let emote (text: string) : IEmote option =
    match Emote.TryParse text with
    | true, custom -> Some(custom :> IEmote)
    | _ ->
        match Emoji.TryParse text with
        | true, emoji -> Some(emoji :> IEmote)
        | _ -> None

/// Discord sends some emoji with the variation selector U+FE0F and some without.
let private key (emote: IEmote) =
    match emote with
    | :? Emote as custom -> string custom.Id
    | emoji -> emoji.Name.Replace("\uFE0F", "")

let choice (menu: RoleMenu) (reaction: IEmote) : RoleChoice option =
    menu.Choices
    |> List.tryFind (fun choice -> emote choice.Emoji |> Option.exists (fun e -> key e = key reaction))

let private footer (exclusive: bool) =
    if exclusive then
        "Pick one by reacting. Remove your reaction to give the role back."
    else
        "React to get a role. Remove your reaction to give it back."

let private isMenu (botId: uint64) (message: IMessage) =
    message.Author.Id = botId
    && message.Embeds
       |> Seq.exists (fun e ->
           e.Footer.HasValue
           && (e.Footer.Value.Text = footer true || e.Footer.Value.Text = footer false))

let private embed (menu: RoleMenu) : Embed =
    let line (choice: RoleChoice) =
        $"""{choice.Emoji} {choice.Label |> Option.defaultValue $"<@&{choice.Role}>"}"""

    EmbedBuilder()
        .WithTitle(menu.Title)
        .WithDescription(menu.Choices |> List.map line |> String.concat "\n")
        .WithFooter(footer menu.Exclusive)
        .Build()

let private same (message: IMessage) (wanted: Embed) =
    message.Embeds
    |> Seq.exists (fun e ->
        e.Title = wanted.Title
        && e.Description = wanted.Description
        && e.Footer.HasValue
        && e.Footer.Value.Text = wanted.Footer.Value.Text)

/// Removes unknown emoji and adds the bot's reaction for each choice.
let private react (message: IUserMessage) (menu: RoleMenu) : Task =
    task {
        let wanted = menu.Choices |> List.choose (fun choice -> emote choice.Emoji)
        let keys = wanted |> List.map key |> Set.ofList
        let current = List.ofSeq message.Reactions

        for reaction in current do
            if not (keys.Contains(key reaction.Key)) then
                do! message.RemoveAllReactionsForEmoteAsync reaction.Key

        for emote in wanted do
            if not (current |> List.exists (fun r -> key r.Key = key emote && r.Value.IsMe)) then
                do! message.AddReactionAsync emote
    }

/// Edits, posts and deletes the bot's menu messages to match `menus`. Returns each message with its menu.
let post (client: DiscordSocketClient) (channel: SocketTextChannel) (menus: RoleMenu list) =
    task {
        let pages = channel.GetMessagesAsync(100)
        let! recent = unbox<IAsyncEnumerable<seq<IMessage>>>(box pages) |> _.FlattenAsync()

        let existing =
            recent
            |> Seq.filter (isMenu client.CurrentUser.Id)
            |> Seq.sortBy _.Id
            |> Seq.cast<IUserMessage>
            |> List.ofSeq

        let posted = ResizeArray<IUserMessage * RoleMenu>()

        for index, menu in List.indexed menus do
            let wanted = embed menu

            let! message =
                match List.tryItem index existing with
                | Some message when same message wanted -> Task.FromResult message
                | Some message ->
                    task {
                        do! message.ModifyAsync(fun properties -> properties.Embed <- wanted)
                        return message
                    }
                | None ->
                    task {
                        let! sent = channel.SendMessageAsync(embed = wanted)
                        return sent :> IUserMessage
                    }

            do! react message menu
            posted.Add(message, menu)

        for index, message in List.indexed existing do
            if index >= menus.Length then
                do! message.DeleteAsync()

        return List.ofSeq posted
    }

let private holds (user: IGuildUser) (role: uint64) = Seq.contains role user.RoleIds

/// Gives the role. In an exclusive menu, also removes the member's other roles and reactions.
let give (message: IUserMessage) (menu: RoleMenu) (user: IGuildUser) (choice: RoleChoice) : Task =
    task {
        if not (holds user choice.Role) then
            do! user.AddRoleAsync choice.Role

        if menu.Exclusive then
            for other in menu.Choices do
                if other.Role <> choice.Role && holds user other.Role then
                    do! user.RemoveRoleAsync other.Role

                    match emote other.Emoji with
                    | Some emoji -> do! message.RemoveReactionAsync(emoji, user.Id)
                    | None -> ()
    }

let take (user: IGuildUser) (choice: RoleChoice) : Task =
    if holds user choice.Role then
        user.RemoveRoleAsync choice.Role
    else
        Task.CompletedTask

/// Gives roles for reactions added while the bot was away and never takes any.
/// Skips `skip`, and members with several picks in an exclusive menu. Returns how many got a role.
let catchUp (guild: SocketGuild) (skip: Set<uint64>) (message: IUserMessage) (menu: RoleMenu) : Task<int> =
    task {
        let picks = Dictionary<uint64, RoleChoice list>()

        for choice in menu.Choices do
            match emote choice.Emoji with
            | Some emoji ->
                do!
                    message.GetReactionUsersAsync(emoji, Int32.MaxValue)
                    |> Paging.fold
                        (fun () page ->
                            for user in page do
                                if not user.IsBot then
                                    picks[user.Id] <-
                                        choice
                                        :: (match picks.TryGetValue user.Id with
                                            | true, earlier -> earlier
                                            | _ -> [])

                            Task.FromResult((), true))
                        ()
            | None -> ()

        let mutable given = 0

        for pick in picks do
            match guild.GetUser pick.Key, pick.Value with
            | null, _ -> ()
            | _ when skip.Contains pick.Key -> ()
            | user, [ choice ] when not (holds user choice.Role) ->
                do! give message menu user choice
                given <- given + 1
            | user, choices when not menu.Exclusive && choices |> List.exists (fun c -> not (holds user c.Role)) ->
                for choice in choices do
                    do! give message menu user choice

                given <- given + 1
            | _ -> ()

        return given
    }

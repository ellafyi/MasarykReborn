namespace Masaryk.Web

open System
open System.Threading
open System.Threading.Tasks
open Discord
open Discord.Rest
open Masaryk.Configuration

/// The server through Discord's API with the bot token. Its channels and roles are fetched again
/// when older than 30 seconds.
type Guild(token: string, guildId: uint64) =
    let client = new DiscordRestClient()
    let gate = new SemaphoreSlim(1, 1)
    let mutable cached: (DateTimeOffset * RestGuild * Validation.Server) option = None

    let fresh () : Task<RestGuild * Validation.Server> =
        task {
            do! gate.WaitAsync()

            try
                match cached with
                | Some(at, guild, server) when DateTimeOffset.UtcNow - at < TimeSpan.FromSeconds 30.0 ->
                    return guild, server
                | _ ->
                    let! guild = client.GetGuildAsync guildId
                    let! server = Validation.ofGuild guild
                    cached <- Some(DateTimeOffset.UtcNow, guild, server)
                    return guild, server
            finally
                gate.Release() |> ignore
        }

    member _.Id = guildId

    member _.Login() : Task = client.LoginAsync(TokenType.Bot, token)

    member _.Server() : Task<Validation.Server> =
        task {
            let! _, server = fresh ()
            return server
        }

    /// Fetches the member every time, so losing Administrator takes effect at once.
    member _.IsAdmin(userId: uint64) : Task<bool> =
        task {
            let! guild, _ = fresh ()

            match! guild.GetUserAsync userId with
            | null -> return false
            | user -> return user.GuildPermissions.Administrator
        }

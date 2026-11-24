module Masaryk.Web.Program

open System
open System.IO
open System.Threading.Tasks
open AspNet.Security.OAuth.Discord
open Microsoft.AspNetCore.Antiforgery
open Microsoft.AspNetCore.Authentication.Cookies
open Microsoft.AspNetCore.Builder
open Microsoft.AspNetCore.DataProtection
open Microsoft.AspNetCore.Http
open Microsoft.AspNetCore.Routing
open Microsoft.Extensions.DependencyInjection
open Masaryk.Postgres

let private required (name: string) =
    match Environment.GetEnvironmentVariable name with
    | value when String.IsNullOrWhiteSpace value -> invalidOp $"{name} environment variable is required."
    | value -> value.Trim()

/// Every page and form of the dashboard.
let map (routes: IEndpointRouteBuilder) (env: Handlers.Env) : unit =
    routes.MapGet(
        "/",
        RequestDelegate(fun ctx ->
            ctx.Response.Redirect "/general"
            Task.CompletedTask)
    )
    |> ignore

    for section in Views.sections do
        routes.MapGet($"/{section.Path}", Handlers.sectionPage env section) |> ignore
        routes.MapPost($"/{section.Path}", Handlers.saveSection env section) |> ignore

    routes.MapGet("/file", Handlers.filePage env) |> ignore
    routes.MapPost("/file", Handlers.saveFile env) |> ignore
    routes.MapPost("/file/check", Handlers.checkFile env) |> ignore

    routes.MapGet("/rows/board", Handlers.row env (fun _ server -> Views.board server (Forms.newKey ()) None))
    |> ignore

    routes.MapGet("/rows/menu", Handlers.row env (fun _ server -> Views.menu server None))
    |> ignore

    routes.MapGet(
        "/rows/role",
        Handlers.row env (fun ctx server -> Views.choice server (string ctx.Request.Query["menu"]) None)
    )
    |> ignore

    routes.MapPost("/logout", Handlers.logout env) |> ignore
    routes.MapGet("/signed-out", Handlers.signedOut) |> ignore

[<EntryPoint>]
let main args =
    let guildId =
        match UInt64.TryParse(required "GUILD_ID") with
        | true, id when id > 0UL -> id
        | _ -> invalidOp "GUILD_ID environment variable must be a positive integer."

    let builder = WebApplication.CreateBuilder args

    builder.Services
        .AddAuthentication(fun options ->
            options.DefaultScheme <- CookieAuthenticationDefaults.AuthenticationScheme
            options.DefaultChallengeScheme <- DiscordAuthenticationDefaults.AuthenticationScheme)
        .AddCookie(fun options ->
            options.Cookie.Name <- "masaryk"
            options.ExpireTimeSpan <- TimeSpan.FromDays 7.0
            options.SlidingExpiration <- true)
        .AddDiscord(fun options ->
            options.ClientId <- required "DISCORD_CLIENT_ID"
            options.ClientSecret <- required "DISCORD_CLIENT_SECRET"
            options.AccessDeniedPath <- PathString "/signed-out")
    |> ignore

    builder.Services.AddAntiforgery(fun options -> options.HeaderName <- "RequestVerificationToken")
    |> ignore

    // Keeps logins valid across restarts. The image sets it to a mounted volume.
    match Environment.GetEnvironmentVariable "DASHBOARD_KEYS" with
    | null
    | "" -> ()
    | path ->
        builder.Services.AddDataProtection().PersistKeysToFileSystem(DirectoryInfo path)
        |> ignore

    let app = builder.Build()
    let guild = Guild(required "BOT_TOKEN", guildId)
    guild.Login().GetAwaiter().GetResult()

    let env: Handlers.Env =
        {
            Guild = guild
            Repository = ConfigurationRepository(Database.fromEnvironment ())
            Antiforgery = app.Services.GetRequiredService<IAntiforgery>()
        }

    app.UseStaticFiles() |> ignore
    app.UseAuthentication() |> ignore

    map app env
    app.Run()
    0

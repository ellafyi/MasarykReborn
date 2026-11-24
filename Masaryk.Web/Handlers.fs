module Masaryk.Web.Handlers

open System
open System.Security.Claims
open System.Threading.Tasks
open Giraffe.ViewEngine
open Microsoft.AspNetCore.Antiforgery
open Microsoft.AspNetCore.Authentication
open Microsoft.AspNetCore.Authentication.Cookies
open Microsoft.AspNetCore.Http
open Masaryk.Configuration
open Masaryk.Postgres

type Env =
    {
        Guild: Guild
        Repository: ConfigurationRepository
        Antiforgery: IAntiforgery
    }

let private write (ctx: HttpContext) (html: string) : Task =
    ctx.Response.ContentType <- "text/html; charset=utf-8"
    ctx.Response.WriteAsync html

let private document (ctx: HttpContext) (node: XmlNode) =
    write ctx (RenderView.AsString.htmlDocument node)

let private fragment (ctx: HttpContext) (nodes: XmlNode list) =
    write ctx (RenderView.AsString.htmlNodes nodes)

let private userId (ctx: HttpContext) =
    uint64 (ctx.User.FindFirstValue ClaimTypes.NameIdentifier)

let private signedIn (env: Env) (ctx: HttpContext) =
    Some(ctx.User.FindFirstValue ClaimTypes.Name, env.Antiforgery.GetAndStoreTokens(ctx).RequestToken)

let private readForm (ctx: HttpContext) : Task<Forms.Form> =
    task {
        let! form = ctx.Request.ReadFormAsync()

        return
            form
            |> Seq.map (fun pair -> pair.Key, pair.Value |> Seq.map string |> List.ofSeq)
            |> Map.ofSeq
    }

/// Lets through only signed-in administrators of the server, checked on every request. Others
/// go to Discord's login, or get a page saying they can't use the dashboard.
let admin (env: Env) (handler: HttpContext -> Task) : RequestDelegate =
    RequestDelegate(fun ctx ->
        task {
            if not ctx.User.Identity.IsAuthenticated then
                if ctx.Request.Headers.ContainsKey "HX-Request" then
                    // A partial update can't follow the login redirect, so reload the whole page.
                    ctx.Response.Headers["HX-Refresh"] <- "true"
                else
                    let back = ctx.Request.Path.Value + ctx.Request.QueryString.Value
                    do! ctx.ChallengeAsync(AuthenticationProperties(RedirectUri = back))
            else
                match! env.Guild.IsAdmin(userId ctx) with
                | false ->
                    ctx.Response.StatusCode <- StatusCodes.Status403Forbidden

                    do!
                        document
                            ctx
                            (Views.page
                                "No access"
                                (signedIn env ctx)
                                None
                                [ p [] [ str "Only administrators of the server can use this dashboard." ] ])
                | true when HttpMethods.IsPost ctx.Request.Method ->
                    match! env.Antiforgery.IsRequestValidAsync ctx with
                    | true -> do! handler ctx
                    | false -> ctx.Response.StatusCode <- StatusCodes.Status400BadRequest
                | true -> do! handler ctx
        })

/// The configuration the bot loads, and its version. Version 0 is the defaults.
let private current (env: Env) : Task<Result<int64 * Configuration, string>> =
    task {
        match! env.Repository.Latest env.Guild.Id with
        | None -> return Ok(0L, Defaults.configuration)
        | Some(version, stored) ->
            match Document.read stored with
            | Ok(_, configuration) -> return Ok(version, configuration)
            | Error problems ->
                let problems = String.concat " " problems
                return Error $"Version {version} doesn't load: {problems}"
    }

let private stale (basedOn: int64) (newer: int64) =
    $"Someone saved version {newer} after you opened version {basedOn}. Reload the page and make your changes again."

/// The same checks as /config import, then a new revision based on `basedOn`.
let private save (env: Env) (ctx: HttpContext) (basedOn: int64) (configuration: Configuration) =
    task {
        let stored = Document.store configuration

        match Document.read stored with
        | Error problems -> return Error problems
        | Ok _ ->
            let! server = env.Guild.Server()

            match Validation.problems server configuration with
            | [] ->
                match! env.Repository.Save(env.Guild.Id, basedOn, stored, userId ctx) with
                | Saved version -> return Ok version
                | Stale newer -> return Error [ stale basedOn newer ]
            | problems -> return Error problems
    }

let private broken (env: Env) (ctx: HttpContext) (problem: string) =
    document ctx (Views.page "Configuration" (signedIn env ctx) None [ p [] [ str problem ] ])

let sectionPage (env: Env) (section: Views.Section) : RequestDelegate =
    admin env (fun ctx ->
        task {
            match! current env with
            | Error problem -> do! broken env ctx problem
            | Ok(version, configuration) ->
                let! server = env.Guild.Server()

                do!
                    document
                        ctx
                        (Views.page
                            section.Title
                            (signedIn env ctx)
                            (Some section.Path)
                            (Views.section section.Path version (section.Fields server configuration)))
        })

let saveSection (env: Env) (section: Views.Section) : RequestDelegate =
    admin env (fun ctx ->
        task {
            let! form = readForm ctx

            let basedOn =
                match Int64.TryParse(Forms.one form "version") with
                | true, version -> version
                | _ -> -1L

            match! current env with
            | Error problem -> do! fragment ctx (Views.refused [ problem ])
            | Ok(version, _) when version <> basedOn -> do! fragment ctx (Views.refused [ stale basedOn version ])
            | Ok(_, configuration) ->
                match section.Parse form configuration with
                | Error problems -> do! fragment ctx (Views.refused problems)
                | Ok changed when Document.store changed = Document.store configuration ->
                    do! fragment ctx [ Views.unchanged ]
                | Ok changed ->
                    match! save env ctx basedOn changed with
                    | Ok version -> do! fragment ctx [ Views.saved version; Views.versionInput version true ]
                    | Error problems -> do! fragment ctx (Views.refused problems)
        })

let filePage (env: Env) : RequestDelegate =
    admin env (fun ctx ->
        task {
            match! current env with
            | Error problem -> do! broken env ctx problem
            | Ok(version, configuration) ->
                do!
                    document
                        ctx
                        (Views.page
                            "File"
                            (signedIn env ctx)
                            (Some "file")
                            (Views.file (Document.export version configuration)))
        })

let checkFile (env: Env) : RequestDelegate =
    admin env (fun ctx ->
        task {
            let! form = readForm ctx

            match Document.read (Forms.all form "file" |> List.tryHead |> Option.defaultValue "") with
            | Error problems -> do! fragment ctx (Views.found problems)
            | Ok(_, configuration) ->
                let! server = env.Guild.Server()

                match Validation.problems server configuration with
                | [] -> do! fragment ctx [ Views.noProblems ]
                | problems -> do! fragment ctx (Views.found problems)
        })

let saveFile (env: Env) : RequestDelegate =
    admin env (fun ctx ->
        task {
            let! form = readForm ctx

            match Document.read (Forms.all form "file" |> List.tryHead |> Option.defaultValue "") with
            | Error problems -> do! fragment ctx (Views.refused problems)
            | Ok(None, _) ->
                do!
                    fragment
                        ctx
                        (Views.refused
                            [
                                "The file has no \"version\". Reload the page and edit the file shown there."
                            ])
            | Ok(Some basedOn, configuration) ->
                match! current env with
                | Ok(version, stored) when version = basedOn && Document.store stored = Document.store configuration ->
                    do! fragment ctx [ Views.unchanged ]
                | _ ->
                    match! save env ctx basedOn configuration with
                    | Ok version ->
                        do!
                            fragment
                                ctx
                                [
                                    Views.saved version
                                    Views.fileArea (Document.export version configuration) true
                                ]
                    | Error problems -> do! fragment ctx (Views.refused problems)
        })

/// A new empty row for a list, added by the page's Add buttons.
let row (env: Env) (render: HttpContext -> Validation.Server -> XmlNode) : RequestDelegate =
    admin env (fun ctx ->
        task {
            let! server = env.Guild.Server()
            do! fragment ctx [ render ctx server ]
        })

let logout (env: Env) : RequestDelegate =
    RequestDelegate(fun ctx ->
        task {
            match! env.Antiforgery.IsRequestValidAsync ctx with
            | true ->
                do! ctx.SignOutAsync CookieAuthenticationDefaults.AuthenticationScheme
                ctx.Response.Redirect "/signed-out"
            | false -> ctx.Response.StatusCode <- StatusCodes.Status400BadRequest
        })

/// After logging out, or when someone cancels Discord's login.
let signedOut: RequestDelegate =
    RequestDelegate(fun ctx ->
        document ctx (Views.page "Signed out" None None [ p [] [ a [ _href "/" ] [ str "Log in with Discord" ] ] ]))

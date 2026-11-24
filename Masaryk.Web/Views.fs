module Masaryk.Web.Views

open Giraffe.ViewEngine
open Masaryk.Configuration
open Masaryk.Configuration.Validation

let private hx (name: string) (value: string) = attr $"hx-{name}" value

let private field (text: string) (hint: string option) (control: XmlNode) =
    p
        []
        [
            label [] [ str text; br []; control ]
            match hint with
            | Some hint ->
                br []
                small [] [ str hint ]
            | None -> ()
        ]

let private checkbox (name: string) (isChecked: bool) (text: string) =
    p
        []
        [
            label
                []
                [
                    input
                        [
                            _type "checkbox"
                            _name name
                            if isChecked then
                                _checked
                        ]
                    str $" {text}"
                ]
        ]

/// Removes the row the button is in.
let private remove (text: string) =
    button [ _type "button"; hx "on:click" "this.closest('[data-row]').remove()" ] [ str text ]

let private add (text: string) (url: string) (target: string) =
    button [ _type "button"; hx "get" url; hx "target" target; hx "swap" "beforeend" ] [ str text ]

let private channelLabel (channel: ServerChannel) =
    match channel.Kind with
    | Voice -> $"🔊 {channel.Name}"
    | Forum -> $"💬 {channel.Name}"
    | Thread -> $"🧵 {channel.Name}"
    | _ -> $"# {channel.Name}"

/// Channels of these kinds, grouped by category in the server's order. A selected channel that
/// isn't among them stays as an option, so saving keeps it and the checks can name it.
let private channelOptions (server: Server) (kinds: ChannelKind list) (selected: Set<uint64>) : XmlNode list =
    let fits (channel: ServerChannel) = List.contains channel.Kind kinds

    let choice (channel: ServerChannel) =
        option
            [
                _value (string channel.Id)
                if selected.Contains channel.Id then
                    _selected
            ]
            [ str (channelLabel channel) ]

    let within category =
        server.Channels
        |> List.filter (fun c -> fits c && c.CategoryId = category)
        |> List.sortBy _.Position

    let shown = server.Channels |> List.filter fits |> List.map _.Id |> Set.ofList

    [
        for id in Set.difference selected shown do
            let text =
                server.Channels
                |> List.tryFind (fun c -> c.Id = id)
                |> Option.map channelLabel
                |> Option.defaultValue $"Unknown channel {id}"

            option [ _value (string id); _selected ] [ str text ]

        for channel in within None do
            choice channel

        for category in
            server.Channels
            |> List.filter (fun c -> c.Kind = Category)
            |> List.sortBy _.Position do
            match within (Some category.Id) with
            | [] -> ()
            | channels -> tag "optgroup" [ attr "label" category.Name ] (List.map choice channels)
    ]

/// Roles the bot could give out, highest first. A selected role that isn't among them stays.
let private roleOptions (server: Server) (selected: uint64 option) : XmlNode list =
    let usable =
        server.Roles
        |> List.filter (fun r -> not r.IsEveryone && not r.IsManaged)
        |> List.sortByDescending _.Position

    [
        match selected with
        | Some id when usable |> List.forall (fun r -> r.Id <> id) ->
            let text =
                server.Roles
                |> List.tryFind (fun r -> r.Id = id)
                |> Option.map _.Name
                |> Option.defaultValue $"Unknown role {id}"

            option [ _value (string id); _selected ] [ str text ]
        | _ -> ()

        for role in usable do
            option
                [
                    _value (string role.Id)
                    if selected = Some role.Id then
                        _selected
                ]
                [ str role.Name ]
    ]

/// With `none`, picking nothing is allowed and shows that text. Without it, the field is required.
let private picker (name: string) (none: string option) (isSet: bool) (options: XmlNode list) =
    select
        [
            _name name
            if none.IsNone then
                _required
        ]
        [
            option
                [
                    _value ""
                    if none.IsNone then
                        _disabled
                    if not isSet then
                        _selected
                ]
                [ str (Option.defaultValue "Pick one" none) ]
            yield! options
        ]

let private ids (value: uint64 option) = value |> Option.toList |> Set.ofList

let general (server: Server) (configuration: Configuration) : XmlNode list =
    [
        field
            "Log channel"
            (Some "Where the bot reports progress and problems. Make it visible to admins only.")
            (picker
                "logChannel"
                (Some "None")
                configuration.LogChannel.IsSome
                (channelOptions server [ Text ] (ids configuration.LogChannel)))
    ]

let board (server: Server) (key: string) (board: Board option) : XmlNode =
    let name field = $"boards.{key}.{field}"

    let mode = board |> Option.map _.Mode |> Option.defaultValue SourceMode.Whitelist

    fieldset
        [ attr "data-row" "" ]
        [
            input [ _type "hidden"; _name "boards"; _value key ]
            field
                "Name"
                None
                (input
                    [
                        _type "text"
                        _name (name "name")
                        _required
                        _value (board |> Option.map _.Name |> Option.defaultValue "")
                    ])
            field
                "Post to"
                None
                (picker
                    (name "target")
                    None
                    board.IsSome
                    (channelOptions server [ Text ] (board |> Option.map _.Target |> ids)))
            field
                "Messages from"
                None
                (select
                    [ _name (name "mode") ]
                    [
                        option
                            [
                                _value "whitelist"
                                if mode = SourceMode.Whitelist then
                                    _selected
                            ]
                            [ str "Only the channels below" ]
                        option
                            [
                                _value "blacklist"
                                if mode = SourceMode.Blacklist then
                                    _selected
                            ]
                            [ str "Every channel except the ones below" ]
                    ])
            field
                "Channels"
                (Some "Ctrl+click picks several.")
                (select
                    [ _name (name "channels"); _multiple; attr "size" "8" ]
                    (channelOptions
                        server
                        [ Text; Voice ]
                        (board |> Option.map _.Channels |> Option.defaultValue Set.empty)))
            field
                "Reactions needed"
                None
                (input
                    [
                        _type "number"
                        _name (name "threshold")
                        attr "min" "1"
                        _required
                        _value (board |> Option.map (fun b -> string b.Threshold) |> Option.defaultValue "10")
                    ])
            checkbox (name "active") (board |> Option.forall _.IsActive) "Active"
            remove "Remove board"
        ]

let starboard (server: Server) (configuration: Configuration) : XmlNode list =
    [
        p
            []
            [
                str
                    "Messages reaching the needed reactions with one emoji are reposted to the board's channel. A message may belong to at most one board."
            ]
        div
            [ _id "boards" ]
            [
                for b in configuration.Boards do
                    board server (Forms.newKey ()) (Some b)
            ]
        add "Add board" "/rows/board" "#boards"
    ]

let courses (server: Server) (configuration: Configuration) : XmlNode list =
    let settings = configuration.Courses

    [
        field
            "Home faculty"
            (Some "Its courses get channel names without a faculty prefix.")
            (input
                [
                    _type "text"
                    _name "homeFaculty"
                    _value (Option.defaultValue "" settings.HomeFaculty)
                ])
        field
            "Interest channel"
            (Some
                "/course join on a course without a channel posts a request here. Without it, members can only join courses that have a channel.")
            (picker
                "interestChannel"
                (Some "None")
                settings.InterestChannel.IsSome
                (channelOptions server [ Text ] (ids settings.InterestChannel)))
        field
            "Members needed to open a channel"
            None
            (input
                [
                    _type "number"
                    _name "minimumMembers"
                    attr "min" "1"
                    _required
                    _value (string settings.MinimumMembers)
                ])
        field
            "Role that sees every course channel"
            None
            (picker "showAllRole" (Some "None") settings.ShowAllRole.IsSome (roleOptions server settings.ShowAllRole))
        field
            "Days of silence before losing course channels"
            (Some "Empty turns this off. It starts only after an admin has looked at /courses prune.")
            (input
                [
                    _type "number"
                    _name "inactiveDays"
                    attr "min" "1"
                    _value (settings.InactiveDays |> Option.map string |> Option.defaultValue "")
                ])
    ]

let touchGrass (server: Server) (configuration: Configuration) : XmlNode list =
    let lockout = configuration.Lockout

    [
        p
            []
            [
                str
                    "/touch-grass takes all roles of whoever uses it and gives them the lockout role, which should have no permissions. The bot hides every channel from it except the timeout channel. Leave both empty to turn /touch-grass off."
            ]
        field
            "Lockout role"
            None
            (picker "lockout.role" (Some "None") lockout.IsSome (roleOptions server (lockout |> Option.map _.RoleId)))
        field
            "Timeout channel"
            None
            (picker
                "lockout.channel"
                (Some "None")
                lockout.IsSome
                (channelOptions server [ Text ] (lockout |> Option.map _.ChannelId |> ids)))
    ]

let choice (server: Server) (menuKey: string) (choice: RoleChoice option) : XmlNode =
    let key = Forms.newKey ()
    let name field = $"menus.{menuKey}.roles.{key}.{field}"
    let role = choice |> Option.map _.Role

    div
        [ attr "data-row" "" ]
        [
            input [ _type "hidden"; _name $"menus.{menuKey}.roles"; _value key ]
            input
                [
                    _type "text"
                    _name (name "emoji")
                    _required
                    attr "list" "server-emoji"
                    attr "placeholder" "Emoji"
                    attr "aria-label" "Emoji"
                    _value (choice |> Option.map _.Emoji |> Option.defaultValue "")
                ]
            picker (name "role") None role.IsSome (roleOptions server role)
            input
                [
                    _type "text"
                    _name (name "label")
                    attr "placeholder" "Label, or empty to show the role"
                    attr "aria-label" "Label"
                    _value (choice |> Option.bind _.Label |> Option.defaultValue "")
                ]
            remove "Remove"
        ]

let menu (server: Server) (menu: RoleMenu option) : XmlNode =
    let key = Forms.newKey ()

    fieldset
        [ attr "data-row" "" ]
        [
            input [ _type "hidden"; _name "menus"; _value key ]
            field
                "Title"
                None
                (input
                    [
                        _type "text"
                        _name $"menus.{key}.title"
                        _required
                        attr "maxlength" "256"
                        _value (menu |> Option.map _.Title |> Option.defaultValue "")
                    ])
            checkbox $"menus.{key}.exclusive" (menu |> Option.exists _.Exclusive) "One role at a time, e.g. colours"
            div
                [ _id $"roles-{key}" ]
                [
                    for c in menu |> Option.map _.Choices |> Option.defaultValue [] do
                        choice server key (Some c)
                ]
            add "Add role" $"/rows/role?menu={key}" $"#roles-{key}"
            remove "Remove menu"
        ]

let roleMenus (server: Server) (configuration: Configuration) : XmlNode list =
    let settings = configuration.RoleMenus

    [
        p
            []
            [
                str
                    "Members pick roles by reacting. The bot posts one message per menu in the channel, in this order. Its own role must be above these roles."
            ]
        field
            "Menu channel"
            (Some "None turns role menus off.")
            (picker
                "roleMenus.channel"
                (Some "None")
                settings.IsSome
                (channelOptions server [ Text ] (settings |> Option.map _.ChannelId |> ids)))
        tag
            "datalist"
            [ _id "server-emoji" ]
            [
                for e in server.Emoji do
                    let prefix = if e.Animated then "a" else ""
                    option [ _value $"<{prefix}:{e.Name}:{e.Id}>" ] [ str e.Name ]
            ]
        div
            [ _id "menus" ]
            [
                for m in settings |> Option.map _.Menus |> Option.defaultValue [] do
                    menu server (Some m)
            ]
        add "Add menu" "/rows/menu" "#menus"
    ]

type Section =
    {
        Path: string
        Title: string
        Fields: Server -> Configuration -> XmlNode list
        Parse: Forms.Form -> Configuration -> Result<Configuration, string list>
    }

/// The sections with a form, in menu order. Everything else is edited as the whole file.
let sections: Section list =
    [
        {
            Path = "general"
            Title = "General"
            Fields = general
            Parse = Forms.general
        }
        {
            Path = "starboard"
            Title = "Starboard"
            Fields = starboard
            Parse = Forms.starboard
        }
        {
            Path = "courses"
            Title = "Courses"
            Fields = courses
            Parse = Forms.courses
        }
        {
            Path = "touch-grass"
            Title = "Touch grass"
            Fields = touchGrass
            Parse = Forms.touchGrass
        }
        {
            Path = "role-menus"
            Title = "Role menus"
            Fields = roleMenus
            Parse = Forms.roleMenus
        }
    ]

let private logout (token: string) (user: string) =
    form
        [ _method "post"; _action "/logout" ]
        [
            input [ _type "hidden"; _name "__RequestVerificationToken"; _value token ]
            button [ _type "submit" ] [ str $"Log out {user}" ]
        ]

/// `user` and `token` are None on pages for people who aren't signed in.
let page (heading: string) (signedIn: (string * string) option) (current: string option) (content: XmlNode list) =
    html
        [ _lang "en" ]
        [
            head
                []
                [
                    meta [ _charset "utf-8" ]
                    meta [ _name "viewport"; _content "width=device-width, initial-scale=1" ]
                    title [] [ str $"{heading} · Masaryk" ]
                    script [ _src "/htmx.min.js" ] []
                ]
            body
                [
                    match signedIn with
                    | Some(_, token) -> hx "headers" $"""{{"RequestVerificationToken": "{token}"}}"""
                    | None -> ()
                ]
                [
                    header
                        []
                        [
                            strong [] [ str "Masaryk" ]
                            match current with
                            | Some current ->
                                nav
                                    []
                                    [
                                        for index, (path, text) in
                                            List.indexed (
                                                (sections |> List.map (fun s -> s.Path, s.Title)) @ [ "file", "File" ]
                                            ) do
                                            if index > 0 then
                                                str " | "

                                            if path = current then
                                                strong [] [ str text ]
                                            else
                                                a [ _href $"/{path}" ] [ str text ]
                                    ]
                            | None -> ()

                            match signedIn with
                            | Some(user, token) -> logout token user
                            | None -> ()

                            hr []
                        ]
                    main [] [ h2 [] [ str heading ]; yield! content ]
                ]
        ]

let versionInput (version: int64) (outOfBand: bool) =
    input
        [
            _type "hidden"
            _id "version"
            _name "version"
            _value (string version)
            if outOfBand then
                hx "swap-oob" "true"
        ]

/// A section's fields in a form that saves through htmx and shows the outcome under it.
let section (path: string) (version: int64) (fields: XmlNode list) : XmlNode list =
    [
        form
            [ hx "post" $"/{path}"; hx "target" "#result" ]
            [
                versionInput version false
                yield! fields
                p [] [ button [ _type "submit" ] [ str "Save" ] ]
            ]
        div [ _id "result"; attr "aria-live" "polite" ] []
    ]

let fileArea (text: string) (outOfBand: bool) =
    textarea
        [
            _id "file"
            _name "file"
            attr "rows" "30"
            attr "spellcheck" "false"
            if outOfBand then
                hx "swap-oob" "true"
        ]
        [ str text ]

let file (text: string) : XmlNode list =
    [
        p
            []
            [
                str
                    "The whole configuration as one file, the same as /config export. Settings without a form, such as the lunch menu restaurants, are edited here."
            ]
        form
            [ hx "post" "/file"; hx "target" "#result" ]
            [
                fileArea text false
                div
                    []
                    [
                        button [ _type "button"; hx "post" "/file/check" ] [ str "Check" ]
                        button [ _type "submit" ] [ str "Save" ]
                    ]
            ]
        div [ _id "result"; attr "aria-live" "polite" ] []
    ]

let saved (version: int64) : XmlNode =
    p [] [ str $"Saved version {version}. The bot uses it right away." ]

let unchanged: XmlNode = p [] [ str "Nothing changed, so nothing was saved." ]

let noProblems: XmlNode = p [] [ str "No problems found." ]

let private problemList (heading: string) (items: string list) : XmlNode list =
    [
        p [] [ str heading ]
        ul
            []
            [
                for item in items do
                    li [] [ str item ]
            ]
    ]

let refused = problemList "Nothing was saved. Fix these first:"

let found = problemList "Fix these before saving:"

/// Reads the dashboard's forms into the configuration. The rows of a list share a key, listed
/// in order under the list's name: `boards=k1`, then `boards.k1.name` and so on.
module Masaryk.Web.Forms

open System
open System.Globalization
open Masaryk.Configuration

type Form = Map<string, string list>

let all (form: Form) (key: string) : string list =
    form |> Map.tryFind key |> Option.defaultValue []

let one (form: Form) (key: string) : string =
    all form key |> List.tryHead |> Option.defaultValue "" |> _.Trim()

/// A key for a new row, unique within the form.
let newKey () =
    Guid.NewGuid().ToString("N").Substring(0, 8)

let private result (errors: ResizeArray<string>) value =
    if errors.Count = 0 then
        Ok value
    else
        Error(List.ofSeq errors)

let private optionalId (errors: ResizeArray<string>) (label: string) (text: string) : uint64 option =
    match UInt64.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture) with
    | _ when text = "" -> None
    | true, id when id > 0UL -> Some id
    | _ ->
        errors.Add $"{label}: isn't a Discord ID"
        None

let private requiredId errors (label: string) (text: string) : uint64 =
    match optionalId errors label text with
    | Some id -> id
    | None ->
        if text = "" then
            errors.Add $"{label}: pick one"

        0UL

let private optionalPositive (errors: ResizeArray<string>) (label: string) (text: string) : int option =
    match Int32.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture) with
    | _ when text = "" -> None
    | true, number when number > 0 -> Some number
    | _ ->
        errors.Add $"{label}: must be a whole number above 0"
        None

let private requiredPositive errors (label: string) (text: string) : int =
    match optionalPositive errors label text with
    | Some number -> number
    | None ->
        if text = "" then
            errors.Add $"{label}: fill it in"

        1

let private text (value: string) = if value = "" then None else Some value

let general (form: Form) (configuration: Configuration) : Result<Configuration, string list> =
    let errors = ResizeArray()
    let logChannel = optionalId errors "Log channel" (one form "logChannel")

    result
        errors
        { configuration with
            LogChannel = logChannel
        }

let courses (form: Form) (configuration: Configuration) : Result<Configuration, string list> =
    let errors = ResizeArray()

    let courses =
        {
            HomeFaculty = text (one form "homeFaculty")
            InterestChannel = optionalId errors "Interest channel" (one form "interestChannel")
            MinimumMembers = requiredPositive errors "Members needed" (one form "minimumMembers")
            ShowAllRole = optionalId errors "Role that sees every course" (one form "showAllRole")
            InactiveDays = optionalPositive errors "Days of silence" (one form "inactiveDays")
        }

    result errors { configuration with Courses = courses }

let touchGrass (form: Form) (configuration: Configuration) : Result<Configuration, string list> =
    let errors = ResizeArray()

    let lockout =
        match
            optionalId errors "Lockout role" (one form "lockout.role"),
            optionalId errors "Timeout channel" (one form "lockout.channel")
        with
        | Some role, Some channel -> Some { RoleId = role; ChannelId = channel }
        | None, None -> None
        | _ ->
            errors.Add "Pick both the role and the channel, or neither to turn /touch-grass off."
            None

    result errors { configuration with Lockout = lockout }

let starboard (form: Form) (configuration: Configuration) : Result<Configuration, string list> =
    let errors = ResizeArray()

    let boards =
        [
            for index, key in List.indexed (all form "boards") do
                let field name = one form $"boards.{key}.{name}"
                let name = field "name"

                let label =
                    if name = "" then
                        $"Board {index + 1}"
                    else
                        $"Board '{name}'"

                if name = "" then
                    errors.Add $"{label}: give it a name"

                {
                    Name = name
                    Target = requiredId errors $"{label} target" (field "target")
                    Mode =
                        if field "mode" = "blacklist" then
                            SourceMode.Blacklist
                        else
                            SourceMode.Whitelist
                    Channels =
                        all form $"boards.{key}.channels"
                        |> List.choose (optionalId errors $"{label} channels")
                        |> Set.ofList
                    Threshold = requiredPositive errors $"{label} reactions" (field "threshold")
                    IsActive = field "active" = "on"
                }
        ]

    result errors { configuration with Boards = boards }

let roleMenus (form: Form) (configuration: Configuration) : Result<Configuration, string list> =
    let errors = ResizeArray()

    let menus =
        [
            for index, key in List.indexed (all form "menus") do
                let field name = one form $"menus.{key}.{name}"
                let title = field "title"

                let label =
                    if title = "" then
                        $"Menu {index + 1}"
                    else
                        $"Menu '{title}'"

                if title = "" then
                    errors.Add $"{label}: give it a title"

                {
                    Title = title
                    Exclusive = field "exclusive" = "on"
                    Choices =
                        [
                            for row in all form $"menus.{key}.roles" do
                                let choice name =
                                    one form $"menus.{key}.roles.{row}.{name}"

                                if choice "emoji" = "" then
                                    errors.Add $"{label}: every role needs an emoji"

                                {
                                    Emoji = choice "emoji"
                                    Role = requiredId errors $"{label} role" (choice "role")
                                    Label = text (choice "label")
                                }
                        ]
                }
        ]

    let settings =
        match optionalId errors "Menu channel" (one form "roleMenus.channel"), menus with
        | Some channel, _ -> Some { ChannelId = channel; Menus = menus }
        | None, [] -> None
        | None, _ ->
            errors.Add "Pick the channel for the menus, or remove them all to turn role menus off."
            None

    result
        errors
        { configuration with
            RoleMenus = settings
        }

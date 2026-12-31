/// Strict JSON for every document of the tool: unknown, missing and null members are errors, and
/// serialization always gives the same bytes for the same value.
module Leana.Evidence.Json

open System.IO
open System.Text
open System.Text.Json
open System.Text.Json.Serialization
open System.Threading

let private options: JsonSerializerOptions =
    JsonSerializerOptions(
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        WriteIndented = true,
        NewLine = "\n"
    )

let serialize (value: 'T) : byte[] =
    Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value, options) + "\n")

let parse<'T when 'T: not struct and 'T: not null> (name: string) (bytes: byte[]) : Result<'T, EvidenceError> =
    try
        let parsed: 'T | null = JsonSerializer.Deserialize<'T>(bytes, options)

        match Option.ofObj parsed with
        | Some value -> Ok value
        | None -> Error(InvalidDocument(name, "the document is null"))
    with :? JsonException as error ->
        Error(InvalidDocument(name, error.Message))

let read<'T when 'T: not struct and 'T: not null> (path: string) (cancel: CancellationToken) : TaskResult<'T> =
    taskResult {
        do! Check.require (File.Exists path) (InvalidDocument(path, "the file does not exist"))
        let! bytes = TaskResult.ofTask (File.ReadAllBytesAsync(path, cancel))
        return! parse<'T> path bytes
    }

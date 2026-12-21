# Dot-sourced: changes one number, a model's context, in the client files that keep their own copy of it. Everything else
# in those files stays as written (they are edited by hand and hold keys), and nothing of them is printed.
#   Set-VsCodeContext <chatLanguageModels.json> <model id> <port> <context>   maxInputTokens = context less maxOutputTokens
#   Set-PiContext <models.json> <model id> <context>                          contextWindow
# Each returns $true when it changed the file. A model the file does not list changes nothing.
. (Join-Path $PSScriptRoot 'replace-file.ps1')

function Edit-FileText([string]$Path, [scriptblock]$Edit) {
    if (-not (Test-Path -LiteralPath $Path)) { return $false }
    # Reading through a StreamReader finds the file's encoding, so a byte order mark is written back as found.
    $reader = [IO.StreamReader]::new($Path, [Text.UTF8Encoding]::new($false), $true)
    try { $text = $reader.ReadToEnd(); $encoding = $reader.CurrentEncoding } finally { $reader.Dispose() }
    Set-FileText $Path (& $Edit $text) $encoding
}

function Set-VsCodeContext([string]$Path, [string]$Id, [int]$Port, [int]$Context) {
    $idPattern = [regex]::Escape($Id)
    Edit-FileText $Path {
        param($text)
        # A model entry is a brace pair with no braces inside.
        [regex]::Replace($text, '\{[^{}]*\}', {
                param($entry)
                $body = $entry.Value
                if ($body -notmatch """id""\s*:\s*""$idPattern""" -or $body -notmatch """url""\s*:\s*""[^""]*:$Port/" -or
                    $body -notmatch '"maxOutputTokens"\s*:\s*(\d+)') { return $body }
                $inputTokens = $Context - [int]$Matches[1]
                $body -replace '("maxInputTokens"\s*:\s*)\d+', "`${1}$inputTokens"
            })
    }
}

function Set-PiContext([string]$Path, [string]$Id, [int]$Context) {
    # From the entry's id to its first contextWindow, never past the next id.
    $pattern = '("id"\s*:\s*"' + [regex]::Escape($Id) + '"(?:(?!"id"\s*:)[\s\S])*?"contextWindow"\s*:\s*)\d+'
    Edit-FileText $Path { param($text) [regex]::Replace($text, $pattern, "`${1}$Context") }
}

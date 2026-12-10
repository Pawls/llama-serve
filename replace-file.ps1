# Dot-sourced by the scripts that rewrite a file a running client watches (opencode's config, VS Code's model list).
#   Set-FileText <path> <text> [<encoding>]    replaces the file in one step, and only when the text differs
# A write in place empties the file first, and a client that reloads at that moment reads half of it; an unchanged
# rewrite would make the client reload for nothing. Returns $true when the file was written.
function Set-FileText([string]$Path, [string]$Text, [Text.Encoding]$Encoding = [Text.UTF8Encoding]::new($false)) {
    if ((Test-Path $Path) -and [IO.File]::ReadAllText($Path) -ceq $Text) { return $false }
    $temp = "$Path.new"
    [IO.File]::WriteAllText($temp, $Text, $Encoding)
    [IO.File]::Move($temp, $Path, $true)
    $true
}

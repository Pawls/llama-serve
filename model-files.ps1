# Facts about model files on disk: size, file id and every hardlink path.
# Dot-source it, then: Get-FileFacts <paths>
# Paths are made full (a router preset's forward slashes become backslashes). A folder expands to the files under it. A missing path comes back with Missing = $true. Symlinks
# inside a folder (the hub's snapshot links) are skipped: their target is counted where it lives. A symlink named
# directly gives its target's facts, the link among its Links. A file that cannot be opened even for its attributes is
# keyed by its path, with a warning. NTFS only; no admin rights.

if (-not ('ModelFiles.Native' -as [type])) {
    Add-Type -Namespace ModelFiles -Name Native -MemberDefinition @'
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct ByHandleInfo {
    public uint Attributes;
    public long CreationTime, LastAccessTime, LastWriteTime;
    public uint VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
}
[DllImport("kernel32.dll", SetLastError = true)]
public static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle h, out ByHandleInfo info);
[DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
public static extern IntPtr FindFirstFileNameW(string path, uint flags, ref uint length, System.Text.StringBuilder name);
[DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
public static extern bool FindNextFileNameW(IntPtr find, ref uint length, System.Text.StringBuilder name);
[DllImport("kernel32.dll")]
public static extern bool FindClose(IntPtr find);
[DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
    uint disposition, uint flags, IntPtr template);

// A handle for the file's attributes alone (FILE_READ_ATTRIBUTES, OPEN_EXISTING), which no other program's sharing
// mode refuses; invalid when the file cannot be opened at all.
public static Microsoft.Win32.SafeHandles.SafeFileHandle OpenForAttributes(string path) {
    return CreateFileW(path, 0x80, 7, IntPtr.Zero, 3, 0, IntPtr.Zero);
}

// Every path that names the same file, as full paths on the file's volume.
public static string[] LinkPaths(string path) {
    var root = System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(path)).TrimEnd('\\');
    var list = new System.Collections.Generic.List<string>();
    uint len = 1024;
    var name = new System.Text.StringBuilder((int)len);
    var find = FindFirstFileNameW(path, 0, ref len, name);
    if (find == new IntPtr(-1)) return new[] { System.IO.Path.GetFullPath(path) };
    try {
        do {
            list.Add(root + name.ToString());
            len = 1024;
            name = new System.Text.StringBuilder((int)len);
        } while (FindNextFileNameW(find, ref len, name));
    } finally { FindClose(find); }
    return list.ToArray();
}
'@
}

function Get-OneFileFact([string]$Path) {
    $full = [System.IO.Path]::GetFullPath($Path)
    $handle = [ModelFiles.Native]::OpenForAttributes($full)
    $info = New-Object ModelFiles.Native+ByHandleInfo
    try { $ok = -not $handle.IsInvalid -and [ModelFiles.Native]::GetFileInformationByHandle($handle, [ref]$info) }
    finally { $handle.Dispose() }
    if (-not $ok) {
        Write-Warning "Cannot read $full; it is sized by its path alone."
        $item = Get-Item -LiteralPath $full -Force -ErrorAction SilentlyContinue
        return [pscustomobject]@{ Path = $full; Bytes = [long]$item.Length; Id = "path:$($full.ToLowerInvariant())"
            Links = @($full); Missing = $false }
    }
    [pscustomobject]@{
        Path    = $full
        Bytes   = ([long]$info.SizeHigh -shl 32) + $info.SizeLow
        Id      = '{0:x8}-{1:x8}{2:x8}' -f $info.VolumeSerial, $info.IndexHigh, $info.IndexLow
        Links   = @([ModelFiles.Native]::LinkPaths($Path))
        Missing = $false
    }
}

# A GGUF named <name>-00001-of-0000N.gguf brings shards 2..N. Only shard 1 does: a model may name a later shard
# alone (Qwen4's --ple-gguf), and its shard 1 is then not in use.
function Expand-Shards([string[]]$Paths) {
    foreach ($path in $Paths) {
        $path
        if ($path -match '^(.*)-00001-of-(\d{5})\.gguf$') {
            foreach ($n in 2..[int]$Matches[2]) { '{0}-{1:d5}-of-{2}.gguf' -f $Matches[1], $n, $Matches[2] }
        }
    }
}

# Hub blobs have snapshot symlinks (hub\models--*\snapshots\<rev>\<name>) that would dangle; a symlink has no size.
function Get-SnapshotLinks([string[]]$Paths) {
    foreach ($path in $Paths) {
        if ($path -notmatch '^(.*\\models--[^\\]+)\\blobs\\[^\\]+$') { continue }
        $snapshots = Join-Path $Matches[1] 'snapshots'
        if (-not (Test-Path -LiteralPath $snapshots)) { continue }
        Get-ChildItem -LiteralPath $snapshots -Recurse -Force | Where-Object {
            $_.LinkType -eq 'SymbolicLink' -and [IO.Path]::GetFullPath($_.Target, $_.DirectoryName) -eq $path
        } | ForEach-Object FullName
    }
}

function Get-FileFacts([string[]]$Paths) {
    foreach ($path in Expand-Shards ($Paths | ForEach-Object { [IO.Path]::GetFullPath($_) })) {
        $item = Get-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
        $symlink = $item -and -not $item.PSIsContainer -and $item.LinkType -eq 'SymbolicLink'
        $target = if ($symlink) { $item.ResolveLinkTarget($true) }
        if (-not $item -or ($symlink -and -not $target.Exists)) {
            [pscustomobject]@{ Path = $path; Bytes = 0; Id = $null; Links = @(); Missing = $true }
            continue
        }
        if ($symlink) {
            $fact = Get-OneFileFact $target.FullName
            $fact.Links = @($fact.Links) + $item.FullName   # removing the entry removes the link with its target
            $fact
            continue
        }
        $files = if ($item.PSIsContainer) {
            Get-ChildItem -LiteralPath $item.FullName -File -Recurse -Force -ErrorAction SilentlyContinue -ErrorVariable denied
            foreach ($e in $denied) { Write-Warning "Cannot list $($e.TargetObject): $($e.Exception.Message)" }
        } else { $item }
        $files | Where-Object { $_.LinkType -in $null, 'HardLink' } | ForEach-Object { Get-OneFileFact $_.FullName }
    }
}

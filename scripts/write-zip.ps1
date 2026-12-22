# Give the same payload the same ZIP metadata on repeated Windows builds.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Directory, [Parameter(Mandatory)][string]$Archive)
$ErrorActionPreference = 'Stop'
$base = (Resolve-Path -LiteralPath $Directory).ProviderPath
$names = [string[]]@(Get-ChildItem -File -Recurse -Force -LiteralPath $base | ForEach-Object {
    [IO.Path]::GetRelativePath($base, $_.FullName).Replace('\','/')
})
[Array]::Sort($names, [StringComparer]::Ordinal)
$zip = [IO.Compression.ZipFile]::Open($Archive, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($name in $names) {
        $entry = $zip.CreateEntry($name, [IO.Compression.CompressionLevel]::Optimal)
        $entry.LastWriteTime = [DateTimeOffset]::new(2000,1,1,0,0,0,[TimeSpan]::Zero)
        $inputFile = [IO.File]::OpenRead((Join-Path $base $name))
        try {
            $stream = $entry.Open()
            try { $inputFile.CopyTo($stream) } finally { $stream.Dispose() }
        } finally { $inputFile.Dispose() }
    }
} finally { $zip.Dispose() }

# Downloads what config\downloads.txt lists: the compiler and its tools as portable programs, nothing is installed in Windows.
# With -Upscalers also AMD's and NVIDIA's libraries for FSR and DLSS. What is already there is skipped.
param([switch]$Upscalers)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = $PSScriptRoot
Add-Type -AssemblyName System.IO.Compression.FileSystem
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
New-Item -ItemType Directory -Force "$root\build" | Out-Null
$wanted = @(Get-Content "$root\config\downloads.txt" | Where-Object { $_ -and $_[0] -ne '#' } | ForEach-Object { , $_.Split('|') } |
    Where-Object { ($Upscalers -or $_[0] -notlike 'sdk\*') -and -not (Test-Path "$root\$($_[0])") })
for ($i = 0; $i -lt $wanted.Count; $i++) {
    $folder, $address, $hash, $parts = $wanted[$i]
    $zip = "$root\build\download.zip"
    "Download: $address"
    $answer = [Net.WebRequest]::Create($address).GetResponse()
    $from = $answer.GetResponseStream()
    $to = [IO.File]::Create($zip)
    try {
        $buffer = New-Object byte[] 1048576
        $done = 0L; $shown = -1
        while (($got = $from.Read($buffer, 0, $buffer.Length)) -gt 0) {
            $to.Write($buffer, 0, $got)
            $done += $got
            $now = [int][Math]::Floor(($i + $done / [Math]::Max(1, $answer.ContentLength)) * 1000 / $wanted.Count)
            if ($now -ne $shown) { "@done $now"; $shown = $now }
        }
    }
    finally { $to.Dispose(); $from.Dispose(); $answer.Dispose() }
    if ((Get-FileHash $zip -Algorithm SHA256).Hash -ne $hash) { throw "The downloaded file is damaged or was replaced: $address" }
    # Unpacked next to its place and then renamed: a folder that exists is complete.
    $part = "$root\$folder.part"
    if (Test-Path $part) { Remove-Item $part -Recurse -Force }
    New-Item -ItemType Directory -Force (Split-Path $part) | Out-Null
    if (-not $parts) { [IO.Compression.ZipFile]::ExtractToDirectory($zip, $part) }
    else {
        $archive = [IO.Compression.ZipFile]::OpenRead($zip)
        foreach ($entry in $archive.Entries) {
            if ($entry.FullName.EndsWith('/') -or -not ($parts.Split(',') | Where-Object { $entry.FullName.StartsWith($_) })) { continue }
            $file = [IO.Path]::GetFullPath("$part\$($entry.FullName)")
            if (-not $file.StartsWith("$part\")) { throw "Unexpected name in the archive: $($entry.FullName)" }
            New-Item -ItemType Directory -Force (Split-Path $file) | Out-Null
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $file, $true)
        }
        $archive.Dispose()
    }
    Move-Item $part "$root\$folder"
    Remove-Item $zip
}

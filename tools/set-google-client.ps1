# Writes the built-in Google OAuth client into Core\GoogleClient.local.cs (git-ignored) from the
# JSON that Google Cloud Console downloads for a "TVs and Limited Input devices" client.
# The secret is never printed. Usage:
#   powershell -File tools\set-google-client.ps1 -Json "$env:USERPROFILE\Downloads\client_secret_....json"
# Without -Json it takes the newest client_secret_*.json in Downloads.
param([string]$Json)

$ErrorActionPreference = 'Stop'
if (-not $Json) {
    $f = Get-ChildItem "$env:USERPROFILE\Downloads" -Filter 'client_secret_*.json' | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $f) { throw 'No client_secret_*.json in Downloads. Pass -Json <path>.' }
    $Json = $f.FullName
}
$o = Get-Content -Raw $Json | ConvertFrom-Json
$c = if ($o.installed) { $o.installed } elseif ($o.web) { $o.web } else { $o }
$id = [string]$c.client_id
$secret = [string]$c.client_secret
if (-not $id.EndsWith('.apps.googleusercontent.com') -or $secret.Length -lt 10) { throw "$Json does not look like an OAuth client JSON." }

function Esc([string]$s) { $s.Replace('\', '\\').Replace('"', '\"') }
$cs = @"
namespace MetroTunes.Core
{
    // Git-ignored. Written by tools\set-google-client.ps1 from the Google Cloud client JSON.
    internal static partial class GoogleClient
    {
        static partial void Fill(ref string id, ref string secret)
        {
            id = "$(Esc $id)";
            secret = "$(Esc $secret)";
        }
    }
}
"@
$out = Join-Path $PSScriptRoot '..\Core\GoogleClient.local.cs'
[IO.File]::WriteAllText([IO.Path]::GetFullPath($out), $cs, (New-Object Text.UTF8Encoding($false)))
Write-Output ("Built-in client set: project " + ($id -split '-')[0] + ", secret written (not shown).")

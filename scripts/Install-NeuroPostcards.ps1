#requires -Version 7.2
# SPDX-License-Identifier: MPL-2.0
# Local preview only. Keep the original images outside the source tree.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Assets,
    [string]$CacheDirectory = (Join-Path $PSScriptRoot '../artifacts/NeuroTheme/OfficialUI')
)
$ErrorActionPreference = 'Stop'
$gallery = Join-Path $Assets 'Postcards'
$files = [ordered]@{
    'https://is1-ssl.mzstatic.com/image/thumb/Music221/v4/a3/97/fd/a397fd72-9105-b764-ea1b-740a967c819f/artwork.jpg/300x300bb.jpg' = 'DB61DE9723D01F884867ADFAC5CC3EF58543068DD20BDCF7CFF09103D53D5CB4'
    'https://is1-ssl.mzstatic.com/image/thumb/Music211/v4/89/58/79/89587917-e96e-3558-6dce-32fa2f357d67/artwork.jpg/300x300bb.jpg' = '50AF9C4DDD7C4B80D3E9DE385D66A70B13E03EC4BA51035A5609001F5779C625'
    'https://vedal.ai/img/models/neuro-happy-look-left.png' = 'AA220AB12A62792C4B3411CA38CEA253F8F40C69ADE8A23FB5ABEF78D876EAB3'
    'https://vedal.ai/img/models/evil-happy-look-right.png' = '6C1CFBE5136FD133282F40862B61100D2E0C9B8BAD12770991EAA4F71D29B58E'
    'https://vedal.ai/img/models/neuro-smug-look-left.png' = '7432914CEF9DE3DF1390448263960A4CBB513C058C1C36A2D9E4378602E42A1C'
    'https://vedal.ai/img/models/evil-smug-look-right.png' = 'FC3A58EB05EAA853244CED295A6F95B80DA7C8B095EF2A2714E123BDBA15740E'
    'https://pbs.twimg.com/media/HINa5hnXIAAlcpQ.jpg?name=medium' = '1AE915D90CE5293B2B6AAF473385F3894B4BF781F474440232D62EA6A74DDCAA'
    'https://pbs.twimg.com/media/HW730eFaQAAFs_U.jpg?name=medium' = 'D00BAFCABB3D7F77E744E132FD4BE0E302312E5123E07C56C42407F4A6C50A89'
    'https://pbs.twimg.com/media/HZ0xAZzXUAAymEF.jpg?name=medium' = 'E76DB5124DB34BD7EAD902537F620BB3C6C82F37B079A9BCE575757B1B38C31D'
    'https://pbs.twimg.com/media/HaYlYjrWIAIUiZp.jpg?name=medium' = '7123BD06DFCF957F267FEBD14461F102A83DBACE975D87AA491A5BD652601A03'
    'https://pbs.twimg.com/media/HWhXMa9b0AA7-4S.jpg?name=medium' = '8CDCE7C150C948A15C2E7EAA0FAC170918C848C11855C70AFD3A1627CA0C7758'
    'https://pbs.twimg.com/media/HZ0iRdabMAAMVmT.jpg?name=medium' = 'CCF0EEE2BC8E3F284F824F974019F478894EFDC818AAD39B5AD76A7B7AAC0BF2'
    'https://pbs.twimg.com/media/HZ7azo7bIAADpRB.jpg?name=medium' = '0F8565198CC838F892C0FA6D18FAF077879AAD99F4BFA82AF50255D6FBC6BA6F'
    'https://pbs.twimg.com/media/GwnCFk1bYAAFUkx.jpg?name=medium' = 'C466E1719AE2C0F06A5AF5F1064DB783D6F57255E3ABDDCA5216067771CA1152'
    'https://blog.neurosama.com/assets/anime_girl_sitting.webp' = '4DB69E31A9DFA745F312F8C3707D6E10754539CC83CF47D4314009425AAC183C'
    'https://swarmsync.app/img/neuro_bg3.png' = '0E2AFE8E5B067396F4746111EEC04262E0C87539F0BAC7EF68CD74D646A2FA2A'
}
[IO.Directory]::CreateDirectory($CacheDirectory) | Out-Null
[IO.Directory]::CreateDirectory($gallery) | Out-Null
foreach ($url in $files.Keys) {
    $name = switch -Wildcard ($url) {
        '*/a397fd72-*/artwork.jpg/*' { 'neuro-full-code.jpg' }
        '*/89587917-*/artwork.jpg/*' { 'evil-do-not-reboot.jpg' }
        default { [IO.Path]::GetFileName(([uri]$url).AbsolutePath) }
    }
    $source = Join-Path $CacheDirectory $name
    if (!(Test-Path -LiteralPath $source)) {
        $tmp = Join-Path $CacheDirectory ([IO.Path]::GetRandomFileName())
        try {
            Invoke-WebRequest -Uri $url -OutFile $tmp -TimeoutSec 40
            if ((Get-FileHash -LiteralPath $tmp).Hash -ne $files[$url]) { throw "Artwork changed: $name" }
            Move-Item -LiteralPath $tmp -Destination $source
        } finally { if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp } }
    }
    if ((Get-FileHash -LiteralPath $source).Hash -ne $files[$url]) { throw "Unexpected cached artwork: $name" }
    Copy-Item -LiteralPath $source -Destination $gallery -Force
}
# Retire only the old poster installed by this script, never a user's replacement.
$oldPoster = Join-Path $gallery 'concert-key-art-960.webp'
if ((Test-Path -LiteralPath $oldPoster -PathType Leaf) -and
    (Get-FileHash -LiteralPath $oldPoster).Hash -eq 'B046A72221B5D6EE999BD4317408995BA984C4BCB28E1DA20C4032E82F550D1A') {
    Remove-Item -LiteralPath $oldPoster
}
@('Neuro-sama and Evil Neuro / Vedal AI — local fan preview', '',
  'Original artwork belongs to its respective owners. No affiliation or endorsement.',
  'These unchanged source files are separate from the MPL-licensed launcher code.',
  'No redistribution permission is implied. Review permissions before publishing.', '',
  'Neuro-sama — full_code (cover): https://music.apple.com/us/album/full-code-ep/6833649644',
  'Evil Neuro — do_not_reboot (cover): https://music.apple.com/us/album/do-not-reboot-ep/6833649710',
  'Neuro and Evil in Neuro''s room — @applisaur, https://x.com/applisaur/status/2054585945609887805',
  'The Light of the Past — @herenjun666, https://x.com/herenjun666/status/2120906028900610426',
  'Reality with you 365 — @ayame113392, https://x.com/ayame113392/status/2133915739337670711 (HZ0xAZzXUAAymEF.jpg)',
  'Merry Christmas — @Baurz1, https://x.com/Baurz1/status/2136436217160020315 (HaYlYjrWIAIUiZp.jpg)',
  'Neuro and Evil as cats — @Ahchive_Be, https://x.com/Ahchive_Be/status/2119039520025031037 (HWhXMa9b0AA7-4S.jpg)',
  'Rain of Summer — @ey_whi, https://x.com/ey_whi/status/2133899545608372363 (HZ0iRdabMAAMVmT.jpg)',
  'Twins on stage — @nonejustnothing, https://x.com/nonejustnothing/status/2134383860972687689 (HZ7azo7bIAADpRB.jpg)',
  'I know somewhere we can hide — @liquain_, https://x.com/liquain_/status/1948301718367928810 (GwnCFk1bYAAFUkx.jpg)',
  'Sources: https://vedal.ai/ | https://blog.neurosama.com/ | https://swarmsync.app/', '') +
  @($files.Keys) | Set-Content -LiteralPath (Join-Path $gallery 'CREDITS.txt') -Encoding utf8
Write-Host "Staged $($files.Count) verified images and sources."

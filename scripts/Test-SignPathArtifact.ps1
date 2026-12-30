# SPDX-License-Identifier: MPL-2.0
# Test certificate only. No machine or user trust store changes.
param(
    [Parameter(Mandatory)][string]$Payload,
    [string]$Bridge
)
$ErrorActionPreference = 'Stop'
$expected = 'D072142E41986A48938752C46706666F2A7FE5AD'
function Assert-TestSignature([string]$Path) {
    $sig = Get-AuthenticodeSignature -LiteralPath $Path
    if ($sig.SignatureType -ne 'Authenticode' -or $sig.SignerCertificate.Thumbprint -ne $expected -or
        $sig.Status -notin @('Valid', 'NotTrusted', 'UnknownError')) {
        throw "Unexpected test signature: $Path, $($sig.Status), $($sig.SignerCertificate.Thumbprint)"
    }
    # The self-signed certificate is deliberately untrusted. Verify the CMS
    # signature and the SHA-256 image digest independently for our PE files.
    $bytes = [IO.File]::ReadAllBytes($Path)
    $pe = [BitConverter]::ToInt32($bytes, 60)
    $optional = $pe + 24
    $checksum = $optional + 64
    $security = $optional + $(switch ([BitConverter]::ToUInt16($bytes, $optional)) {
        267 { 128 }
        523 { 144 }
        default { throw 'Unsupported PE format' }
    })
    $cert = [BitConverter]::ToInt32($bytes, $security)
    $size = [BitConverter]::ToInt32($bytes, $security + 4)
    if ($cert -le $security + 8 -or $size -le 8 -or $cert + $size -ne $bytes.Length) { throw 'Invalid certificate table' }
    $cms = [Security.Cryptography.Pkcs.SignedCms]::new()
    $blob = [byte[]]::new($size - 8)
    [Array]::Copy($bytes, ($cert + 8), $blob, 0, $blob.Length)
    $cms.Decode($blob)
    $cms.CheckSignature($true)
    if ($cms.SignerInfos.Count -ne 1 -or $cms.SignerInfos[0].Certificate.Thumbprint -ne $expected -or
        $cms.ContentInfo.ContentType.Value -ne '1.3.6.1.4.1.311.2.1.4') { throw 'Unexpected CMS signer or content' }
    $reader = [System.Formats.Asn1.AsnReader]::new([ReadOnlyMemory[byte]]::new($cms.ContentInfo.Content), 'BER')
    $image = $reader.ReadSequence()
    $null = $image.ReadEncodedValue()
    $digest = $image.ReadSequence()
    if ($digest.ReadSequence().ReadObjectIdentifier() -ne '2.16.840.1.101.3.4.2.1') { throw 'Expected SHA-256' }
    $hash = [Security.Cryptography.IncrementalHash]::CreateHash('SHA256')
    try {
        $hash.AppendData($bytes, 0, $checksum)
        $hash.AppendData($bytes, ($checksum + 4), ($security - $checksum - 4))
        $hash.AppendData($bytes, ($security + 8), ($cert - $security - 8))
        if ([Convert]::ToHexString($hash.GetHashAndReset()) -ne [Convert]::ToHexString($digest.ReadOctetString())) {
            throw 'The signed PE image was modified'
        }
    } finally { $hash.Dispose() }
    Write-Host "Verified test signature $Path ($expected)"
}
Assert-TestSignature $Payload
if (!$Bridge) { return }
Assert-TestSignature $Bridge
if ([Reflection.AssemblyName]::GetAssemblyName($Bridge).Name -cne 'LivingPCL' -or
    [Diagnostics.FileVersionInfo]::GetVersionInfo($Bridge).ProductName -cne 'LivingPCL') {
    throw 'Unexpected legacy update identity'
}
$assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($Bridge))
$resource = $assembly.GetManifestResourceStream('PCLLivingFork.Payload.gz')
$stream = [IO.Compression.GZipStream]::new($resource, [IO.Compression.CompressionMode]::Decompress)
try { $embedded = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
finally { $stream.Dispose() }
if ($embedded -ne (Get-FileHash -LiteralPath $Payload -Algorithm SHA256).Hash) { throw 'Embedded payload mismatch' }
Write-Host "Verified embedded signed payload $embedded"

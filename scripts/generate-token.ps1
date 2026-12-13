param(
    [ValidateSet("user", "admin")]
    [string]$Role = "user",
    [string]$Subject = "",
    [string]$Issuer = "scm-4394-auth",
    [string]$Audience = "scm-4394-api",
    [int]$ExpiresInSeconds = 3600,
    [string]$SigningKey = $env:JWT_SIGNING_KEY
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($SigningKey)) {
    throw "JWT signing key is missing. Set `$env:JWT_SIGNING_KEY or pass -SigningKey at runtime."
}

$keyBytes = [System.Text.Encoding]::UTF8.GetBytes($SigningKey)
if ($keyBytes.Length -lt 32) {
    throw "JWT_SIGNING_KEY must be at least 32 bytes (256 bits) for HS256."
}

if ([string]::IsNullOrWhiteSpace($Subject)) {
    $Subject = if ($Role -eq "admin") { "dummy-admin" } else { "dummy-student" }
}

function ConvertTo-Base64Url([byte[]]$Bytes) {
    return [Convert]::ToBase64String($Bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')
}

$now = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
$exp = $now + $ExpiresInSeconds
$nbf = [Math]::Min($now - 5, $exp - 5)

$headerJson = (@{ alg = "HS256"; typ = "JWT" } | ConvertTo-Json -Compress)
$payloadJson = (@{
    sub  = $Subject
    role = $Role
    iss  = $Issuer
    aud  = $Audience
    iat  = $now
    nbf  = $nbf
    exp  = $exp
} | ConvertTo-Json -Compress)

$headerPart = ConvertTo-Base64Url ([System.Text.Encoding]::UTF8.GetBytes($headerJson))
$payloadPart = ConvertTo-Base64Url ([System.Text.Encoding]::UTF8.GetBytes($payloadJson))
$signingInput = "$headerPart.$payloadPart"

$hmac = [System.Security.Cryptography.HMACSHA256]::new($keyBytes)
try {
    $sigBytes = $hmac.ComputeHash([System.Text.Encoding]::UTF8.GetBytes($signingInput))
}
finally {
    $hmac.Dispose()
}

$sigPart = ConvertTo-Base64Url $sigBytes
Write-Output "$signingInput.$sigPart"

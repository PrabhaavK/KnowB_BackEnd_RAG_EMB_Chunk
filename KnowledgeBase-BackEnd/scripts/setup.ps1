<#
  KnowledgeHub AI – first-time backend setup (Windows, PowerShell 7+).
  Usage:  ./scripts/setup.ps1 -GroqKey "gsk_..." [-NomicKey "nk-..."] [-AdminPassword "Str0ng!Passw0rd"]
#>
param(
  [Parameter(Mandatory = $true)][string]$GroqKey,
  [string]$NomicKey = "",
  [string]$AdminPassword = ""
)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$api  = Join-Path $root "KnowBase.API"

Write-Host "Checking .NET SDK..." -ForegroundColor Cyan
$sdk = (dotnet --version)
if (-not $sdk.StartsWith("10.")) { Write-Warning "Expected .NET 10 SDK, found $sdk" }

Write-Host "Ensuring LocalDB instance MSSQLLocalDB is running..." -ForegroundColor Cyan
try { sqllocaldb start MSSQLLocalDB | Out-Null } catch { Write-Warning "sqllocaldb not found – install SQL Server Express LocalDB." }

Write-Host "Storing secrets (dotnet user-secrets)..." -ForegroundColor Cyan
Push-Location $api
dotnet user-secrets set "Ai:Chat:ApiKey" $GroqKey | Out-Null
if ($NomicKey) { dotnet user-secrets set "Ai:Embedding:ApiKey" $NomicKey | Out-Null }
else { Write-Warning "No Nomic key – embeddings fall back to the Local hashing provider (works offline, lower retrieval quality)." }
$bytes = New-Object byte[] 48; [System.Security.Cryptography.RandomNumberGenerator]::Fill($bytes)
dotnet user-secrets set "Jwt:SigningKey" ([Convert]::ToBase64String($bytes)) | Out-Null
if ($AdminPassword) { dotnet user-secrets set "Seed:AdminPassword" $AdminPassword | Out-Null }
Pop-Location

Write-Host "Restoring and building..." -ForegroundColor Cyan
dotnet build (Join-Path $root "KnowledgeBase.slnx") -c Debug

Write-Host "Done. Run:  dotnet run --project KnowBase.API" -ForegroundColor Green
Write-Host "The database, schemas, stored procedures and seed data are created on first start." -ForegroundColor Green

<#
  Optional: switch from EnsureCreated to EF Core migrations.
  Usage:  ./scripts/migrate.ps1 [-Name Initial] [-DropFirst]
  Once a migration exists, the API applies migrations on startup instead of EnsureCreated.
#>
param([string]$Name = "Initial", [switch]$DropFirst)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
dotnet tool restore 2>$null
if (-not (Get-Command dotnet-ef -ErrorAction SilentlyContinue)) { dotnet tool install --global dotnet-ef }
$p = @("--project", (Join-Path $root "KnowledgeBase.Persistence"), "--startup-project", (Join-Path $root "KnowBase.API"))
if ($DropFirst) { dotnet ef database drop --force @p }
dotnet ef migrations add $Name --output-dir Migrations @p
dotnet ef database update @p

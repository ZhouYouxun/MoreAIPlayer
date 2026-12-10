param(
    [string]$Root = (Split-Path -Parent $PSScriptRoot),
    [string]$ThoriumAssembly = ''
)
$ErrorActionPreference = 'Stop'
[xml]$targets = Get-Content -LiteralPath (Join-Path $Root '..\tModLoader.targets') -Raw
$tmlRoot = Split-Path -Parent $targets.Project.Import.Project
$modDll = Join-Path $Root 'bin\Debug\net8.0\MoreAIPlayer.dll'
if (-not (Test-Path -LiteralPath $modDll)) { throw 'Build the source before running regression checks.' }
$scratch = Join-Path ([IO.Path]::GetTempPath()) ('MoreAIPlayer-checks-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $scratch | Out-Null
$fna = Get-ChildItem -LiteralPath (Join-Path $tmlRoot 'Libraries') -Recurse -Filter FNA.dll | Select-Object -First 1
$project = @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><EnableDefaultCompileItems>false</EnableDefaultCompileItems></PropertyGroup>
  <ItemGroup>
    <Compile Include="Program.cs" />
    <Reference Include="MoreAIPlayer"><HintPath>$modDll</HintPath><Private>false</Private></Reference>
    <Reference Include="tModLoader"><HintPath>$tmlRoot\tModLoader.dll</HintPath><Private>false</Private></Reference>
    <Reference Include="FNA"><HintPath>$($fna.FullName)</HintPath><Private>false</Private></Reference>
  </ItemGroup>
</Project>
"@
Set-Content -LiteralPath (Join-Path $scratch 'Checks.csproj') -Value $project -Encoding utf8
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'community_regression_tests.cs.txt') -Destination (Join-Path $scratch 'Program.cs')
dotnet build (Join-Path $scratch 'Checks.csproj') -v:quiet
if ($LASTEXITCODE -ne 0) { throw 'Regression harness failed to build.' }
dotnet (Join-Path $scratch 'bin\Debug\net8.0\Checks.dll') $tmlRoot $modDll $ThoriumAssembly
if ($LASTEXITCODE -ne 0) { throw "Regression checks failed; harness retained at $scratch" }

<#
.SYNOPSIS
    Builds, tests, packs, validates, and optionally pushes all TableStorage NuGet packages.

.PARAMETER VersionSuffix
    Optional prerelease version suffix (e.g. "preview.2" or "" for GA).
    When omitted, reads <VersionSuffix> from Directory.Build.props.

.PARAMETER SkipTests
    Skip running the solution test suite.

.PARAMETER SkipDeprecated
    Skip packing and validating the 3 deprecated stub packages under Deprecated/.

.PARAMETER Push
    Push generated packages to the NuGet source. Never pushes unless explicitly specified.

.PARAMETER ApiKey
    NuGet API key used when -Push is specified. Falls back to $env:NUGET_API_KEY.

.PARAMETER Source
    NuGet feed URL used when -Push is specified or shown in the summary command.
#>
[CmdletBinding()]
param(
    [string]$VersionSuffix,
    [switch]$SkipTests,
    [switch]$SkipDeprecated,
    [switch]$Push,
    [string]$ApiKey,
    [string]$Source = 'https://api.nuget.org/v3/index.json'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

Add-Type -AssemblyName System.IO.Compression.FileSystem

$repoRoot = Split-Path -Parent $PSScriptRoot
$propsPath = Join-Path $repoRoot 'Directory.Build.props'
$solutionPath = Join-Path $repoRoot 'TableStorage.slnx'
$packagesDir = Join-Path $repoRoot 'Packages'

function Invoke-DotNet {
    param(
        [Parameter(Mandatory)]
        [string[]]$Arguments,
        [string]$DisplayCommand
    )

    $shown = if ($DisplayCommand) { $DisplayCommand } else { "dotnet $($Arguments -join ' ')" }
    Write-Host "`n==> $shown" -ForegroundColor Cyan

    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "Command failed with exit code ${LASTEXITCODE}: $shown"
    }
}

# Fail fast if -Push is requested without an API key.
$effectiveApiKey = $null
if ($Push) {
    $effectiveApiKey = if (-not [string]::IsNullOrWhiteSpace($ApiKey)) { $ApiKey } else { $env:NUGET_API_KEY }
    if ([string]::IsNullOrWhiteSpace($effectiveApiKey)) {
        throw 'Cannot push packages: -Push was specified, but neither -ApiKey nor $env:NUGET_API_KEY is set.'
    }
}

# 1. Parse version metadata from Directory.Build.props.
if (-not (Test-Path -LiteralPath $propsPath)) {
    throw "Directory.Build.props not found at '$propsPath'."
}

[xml]$propsXml = Get-Content -LiteralPath $propsPath -Raw
$majorMinorNode = $propsXml.SelectSingleNode('/Project/PropertyGroup/MajorMinorVersion')
$buildVersionNode = $propsXml.SelectSingleNode('/Project/PropertyGroup/BuildVersion')
$defaultSuffixNode = $propsXml.SelectSingleNode('/Project/PropertyGroup/VersionSuffix')

if ($null -eq $majorMinorNode -or [string]::IsNullOrWhiteSpace($majorMinorNode.InnerText)) {
    throw 'Could not parse <MajorMinorVersion> from Directory.Build.props.'
}
if ($null -eq $buildVersionNode -or [string]::IsNullOrWhiteSpace($buildVersionNode.InnerText)) {
    throw 'Could not parse <BuildVersion> from Directory.Build.props.'
}

$majorMinor = $majorMinorNode.InnerText.Trim()
$buildVersion = $buildVersionNode.InnerText.Trim()
$defaultSuffix = if ($null -ne $defaultSuffixNode) { $defaultSuffixNode.InnerText.Trim() } else { '' }

if ($majorMinor -notmatch '^\d+\.\d+$') {
    throw "Unexpected <MajorMinorVersion> format '$majorMinor' (expected 'Major.Minor')."
}
if ($buildVersion -notmatch '^\d+$') {
    throw "Unexpected <BuildVersion> format '$buildVersion' (expected integer)."
}

$isVersionSuffixBound = $PSBoundParameters.ContainsKey('VersionSuffix')
$effectiveSuffix = if ($isVersionSuffixBound) { $VersionSuffix.Trim() } else { $defaultSuffix }

$major = [int]($majorMinor.Split('.')[0])
$nextMajor = "$($major + 1).0"
$versionPrefix = "$majorMinor.$buildVersion"
$expectedVersion = if ([string]::IsNullOrEmpty($effectiveSuffix)) { $versionPrefix } else { "$versionPrefix-$effectiveSuffix" }

# NuGet normalizes 2-part versions in .nuspec (e.g. 7.0 -> 7.0.0, 8.0 -> 8.0.0).
$expectedMinDependency = if ([string]::IsNullOrEmpty($effectiveSuffix)) { "$majorMinor.0" } else { $expectedVersion }
$expectedDependencyRange = "[$expectedMinDependency, $nextMajor.0)"

$versionArgs = if ($isVersionSuffixBound) { @("-p:VersionSuffix=$effectiveSuffix") } else { @() }

Write-Host "Packing TableStorage version '$expectedVersion' (expected internal dependency range: $expectedDependencyRange)" -ForegroundColor Green

# 2. Ensure Packages/ exists and clean any stale .nupkg / .snupkg files.
New-Item -ItemType Directory -Path $packagesDir -Force | Out-Null
$existingPackages = @(Get-ChildItem -LiteralPath $packagesDir -File | Where-Object { $_.Extension -in '.nupkg', '.snupkg' })
if ($existingPackages.Count -gt 0) {
    Write-Host "Cleaning $($existingPackages.Count) existing package file(s) from '$packagesDir'..."
    $existingPackages | Remove-Item -Force
}

# 3. Build and pack TableStorage.slnx in Release (disable GeneratePackageOnBuild during build to avoid packing twice).
Invoke-DotNet -Arguments (@('build', $solutionPath, '-c', 'Release', '-p:GeneratePackageOnBuild=false') + $versionArgs)
Invoke-DotNet -Arguments (@('pack', $solutionPath, '-c', 'Release', '--no-build') + $versionArgs)

# 4. Run tests unless -SkipTests was passed (Microsoft.Testing.Platform via global.json).
if (-not $SkipTests) {
    Invoke-DotNet -Arguments @('test', '--solution', $solutionPath, '-c', 'Release', '--no-build')
}
else {
    Write-Host "`n==> Skipping tests (-SkipTests)." -ForegroundColor Yellow
}

# 5. Pack deprecated stub projects unless -SkipDeprecated was passed.
$deprecatedSpecs = @(
    @{
        Id          = 'TableStorage.Fluent'
        ProjectPath = Join-Path $repoRoot 'Deprecated\TableStorage.Fluent\TableStorage.Fluent.csproj'
        Replacement = 'TableStorage'
    },
    @{
        Id          = 'TableStorage.Fluent.Extended'
        ProjectPath = Join-Path $repoRoot 'Deprecated\TableStorage.Fluent.Extended\TableStorage.Fluent.Extended.csproj'
        Replacement = 'TableStorage'
    },
    @{
        Id          = 'TableStorage.Fluent.RuntimeCompilations'
        ProjectPath = Join-Path $repoRoot 'Deprecated\TableStorage.Fluent.RuntimeCompilations\TableStorage.Fluent.RuntimeCompilations.csproj'
        Replacement = 'TableStorage.RuntimeCompilations'
    }
)

if (-not $SkipDeprecated) {
    foreach ($spec in $deprecatedSpecs) {
        if (-not (Test-Path -LiteralPath $spec.ProjectPath)) {
            throw "Deprecated project not found at '$($spec.ProjectPath)'."
        }
        # Directory.Build.props sets IncludeSource=true, which still emits an empty .snupkg even when IncludeSymbols=false.
        Invoke-DotNet -Arguments (@('pack', $spec.ProjectPath, '-c', 'Release', '-p:IncludeSource=false') + $versionArgs)
    }
}
else {
    Write-Host "`n==> Skipping deprecated packages (-SkipDeprecated)." -ForegroundColor Yellow
}

# 6. Validate generated packages in Packages/.
Write-Host "`n==> Validating generated packages in '$packagesDir'..." -ForegroundColor Cyan

$activeIds = @(
    'TableStorage.Core',
    'TableStorage',
    'TableStorage.Blobs',
    'TableStorage.RuntimeCompilations',
    'TableStorage.Blobs.RuntimeCompilations',
    'TableStorage.EntityFrameworkCore',
    'TableStorage.Blobs.EntityFrameworkCore'
)

$deprecatedById = @{}
if (-not $SkipDeprecated) {
    foreach ($spec in $deprecatedSpecs) {
        $deprecatedById[$spec.Id] = $spec
    }
}

$expectedPackageIds = @($activeIds)
if (-not $SkipDeprecated) {
    $expectedPackageIds += @($deprecatedSpecs | ForEach-Object { $_.Id })
}

$expectedNupkgs = @($expectedPackageIds | ForEach-Object { "$_.$expectedVersion.nupkg" } | Sort-Object)
$expectedSnupkgs = @($activeIds | ForEach-Object { "$_.$expectedVersion.snupkg" } | Sort-Object)

$actualNupkgs = @(Get-ChildItem -LiteralPath $packagesDir -Filter '*.nupkg' -File | Select-Object -ExpandProperty Name | Sort-Object)
$actualSnupkgs = @(Get-ChildItem -LiteralPath $packagesDir -Filter '*.snupkg' -File | Select-Object -ExpandProperty Name | Sort-Object)

$errors = [System.Collections.Generic.List[string]]::new()

$missingNupkgs = @($expectedNupkgs | Where-Object { $_ -notin $actualNupkgs })
$unexpectedNupkgs = @($actualNupkgs | Where-Object { $_ -notin $expectedNupkgs })
if ($missingNupkgs.Count -gt 0) {
    $errors.Add("Missing expected .nupkg file(s): $($missingNupkgs -join ', ')")
}
if ($unexpectedNupkgs.Count -gt 0) {
    $errors.Add("Unexpected/stale .nupkg file(s): $($unexpectedNupkgs -join ', ')")
}

$missingSnupkgs = @($expectedSnupkgs | Where-Object { $_ -notin $actualSnupkgs })
$unexpectedSnupkgs = @($actualSnupkgs | Where-Object { $_ -notin $expectedSnupkgs })
if ($missingSnupkgs.Count -gt 0) {
    $errors.Add("Missing expected .snupkg file(s): $($missingSnupkgs -join ', ')")
}
if ($unexpectedSnupkgs.Count -gt 0) {
    $errors.Add("Unexpected/stale .snupkg file(s): $($unexpectedSnupkgs -join ', ')")
}

$verifiedPackages = [System.Collections.Generic.List[pscustomobject]]::new()

foreach ($id in $expectedPackageIds) {
    $fileName = "$id.$expectedVersion.nupkg"
    $fullPath = Join-Path $packagesDir $fileName
    if (-not (Test-Path -LiteralPath $fullPath)) {
        continue
    }

    $zip = [System.IO.Compression.ZipFile]::OpenRead($fullPath)
    try {
        $entryNames = @($zip.Entries | ForEach-Object { $_.FullName.Replace('\', '/') })
        $nuspecEntry = $zip.Entries | Where-Object { $_.FullName -like '*.nuspec' -and $_.FullName -notlike '*/*' -and $_.FullName -notlike '*\*' } | Select-Object -First 1

        if ($null -eq $nuspecEntry) {
            $errors.Add("${fileName}: missing root .nuspec entry.")
            continue
        }

        $reader = [System.IO.StreamReader]::new($nuspecEntry.Open())
        try {
            [xml]$nuspecXml = $reader.ReadToEnd()
        }
        finally {
            $reader.Dispose()
        }

        $nsMgr = [System.Xml.XmlNamespaceManager]::new($nuspecXml.NameTable)
        $nsUri = $nuspecXml.DocumentElement.NamespaceURI
        if (-not [string]::IsNullOrEmpty($nsUri)) {
            $nsMgr.AddNamespace('ns', $nsUri)
            $prefix = 'ns:'
        }
        else {
            $prefix = ''
        }

        $idNode = $nuspecXml.SelectSingleNode("/${prefix}package/${prefix}metadata/${prefix}id", $nsMgr)
        $versionNode = $nuspecXml.SelectSingleNode("/${prefix}package/${prefix}metadata/${prefix}version", $nsMgr)

        $actualId = if ($null -ne $idNode) { $idNode.InnerText.Trim() } else { '' }
        $actualVersion = if ($null -ne $versionNode) { $versionNode.InnerText.Trim() } else { '' }

        if ($actualId -ne $id) {
            $errors.Add("${fileName}: expected nuspec <id> '$id', found '$actualId'.")
        }
        if ($actualVersion -ne $expectedVersion) {
            $errors.Add("${fileName}: expected nuspec <version> '$expectedVersion', found '$actualVersion'.")
        }

        # Validate every internal TableStorage* dependency range.
        $allDependencies = @($nuspecXml.SelectNodes("//${prefix}dependencies//${prefix}dependency", $nsMgr))

        foreach ($dep in $allDependencies) {
            $depId = $dep.GetAttribute('id')
            $depVersion = $dep.GetAttribute('version')
            if ($depId -match '^TableStorage(\.|$)') {
                if ($depVersion -ne $expectedDependencyRange) {
                    $errors.Add("${fileName}: internal dependency '$depId' has version '$depVersion', expected '$expectedDependencyRange'.")
                }
            }
        }

        # Package-specific content checks.
        if ($id -eq 'TableStorage.Core') {
            $requiredCoreEntries = @(
                'analyzers/dotnet/cs/TableStorage.SourceGenerators.dll',
                'build/TableStorage.Core.props',
                'README.md',
                'TableStorage.png'
            )
            foreach ($required in $requiredCoreEntries) {
                if ($required -notin $entryNames) {
                    $errors.Add("${fileName}: missing required entry '$required'.")
                }
            }
        }

        $isDeprecated = $deprecatedById.ContainsKey($id)
        if ($isDeprecated) {
            $libEntries = @($entryNames | Where-Object { $_ -like 'lib/*' })
            if ($libEntries.Count -gt 0) {
                $errors.Add("${fileName}: deprecated stub package must not contain lib/ entries, found: $($libEntries -join ', ').")
            }

            $expectedReplacement = $deprecatedById[$id].Replacement
            $groups = @($nuspecXml.SelectNodes("//${prefix}dependencies/${prefix}group", $nsMgr))
            if ($groups.Count -eq 0) {
                $errors.Add("${fileName}: deprecated stub package has no <dependencies>/<group> entries.")
            }
            else {
                foreach ($group in $groups) {
                    $tfm = $group.GetAttribute('targetFramework')
                    $groupDeps = @($group.SelectNodes("${prefix}dependency", $nsMgr))
                    $replacementDep = $groupDeps | Where-Object { $_.GetAttribute('id') -eq $expectedReplacement } | Select-Object -First 1
                    if ($null -eq $replacementDep) {
                        $errors.Add("${fileName}: targetFramework '$tfm' is missing expected replacement dependency '$expectedReplacement'.")
                    }
                    elseif ($replacementDep.GetAttribute('version') -ne $expectedDependencyRange) {
                        $errors.Add("${fileName}: replacement dependency '$expectedReplacement' in '$tfm' has version '$($replacementDep.GetAttribute('version'))', expected '$expectedDependencyRange'.")
                    }
                }
            }
        }

        $fileInfo = Get-Item -LiteralPath $fullPath
        $verifiedPackages.Add([pscustomobject]@{
            Package = $id
            Version = $actualVersion
            Kind    = if ($isDeprecated) { 'Deprecated' } else { 'Active' }
            Symbols = if ($isDeprecated) { 'No' } else { 'Yes' }
            SizeKB  = [math]::Round($fileInfo.Length / 1KB, 1)
        })
    }
    finally {
        $zip.Dispose()
    }
}

if ($errors.Count -gt 0) {
    Write-Host "`nPackage validation failed with $($errors.Count) error(s):" -ForegroundColor Red
    foreach ($err in $errors) {
        Write-Host "  - $err" -ForegroundColor Red
    }
    throw "Package validation failed ($($errors.Count) error(s))."
}

# 7. Print summary and push if requested.
Write-Host "`nVerified $($actualNupkgs.Count) .nupkg and $($actualSnupkgs.Count) .snupkg package(s) for version $expectedVersion`:" -ForegroundColor Green
$verifiedPackages | Format-Table -AutoSize | Out-String | Write-Host

if (-not $Push) {
    Write-Host 'Dry run complete (no packages were pushed). To publish, run:' -ForegroundColor Yellow
    Write-Host "  dotnet nuget push `"Packages\*.nupkg`" --source $Source --api-key <NUGET_API_KEY> --skip-duplicate"
}
else {
    $nupkgGlob = Join-Path $packagesDir '*.nupkg'
    Invoke-DotNet `
        -Arguments @('nuget', 'push', $nupkgGlob, '--source', $Source, '--api-key', $effectiveApiKey, '--skip-duplicate') `
        -DisplayCommand "dotnet nuget push `"Packages\*.nupkg`" --source $Source --api-key *** --skip-duplicate"
    Write-Host "`nSuccessfully pushed packages to $Source." -ForegroundColor Green
}

param(
    [Parameter(Mandatory = $true)][string]$ClientAssembly,
    [Parameter(Mandatory = $true)][string]$Workspace,
    [Parameter(Mandatory = $true)][string]$EvidenceDirectory,
    [Parameter(Mandatory = $true)][string]$ScratchDirectory,
    [string]$BannerlordPath
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
trap { [Console]::Error.WriteLine($_.Exception.ToString() + [Environment]::NewLine + $_.ScriptStackTrace); exit 1 }
if ($env:REIGN_VALIDATION_MODE -ne '1') { throw 'This probe requires canonical isolated validation.' }
function Require([bool]$Condition, [string]$Message) { if (!$Condition) { throw $Message } }
function Hash([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }
$scratch = [IO.Path]::GetFullPath($ScratchDirectory)
$scratchParent = [IO.Path]::GetFullPath((Join-Path $Workspace '.codex-build\tavern-portrait-scratch'))
Require ([IO.Path]::GetDirectoryName($scratch) -eq $scratchParent -and [IO.Path]::GetFileName($scratch) -cmatch '^reign-tavern-shared-[a-f0-9]{32}$') 'Invalid parent-owned portrait scratch path.'
[IO.Directory]::CreateDirectory($scratch) | Out-Null
function Progress([string]$Stage) {
    @{stage=$Stage; utc=[DateTime]::UtcNow.ToString('o')} | ConvertTo-Json -Compress |
        Set-Content -LiteralPath (Join-Path $EvidenceDirectory 'progress.json')
}

Progress 'loading-client'
$script:assemblyRoots = @([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($ClientAssembly)))
if ($BannerlordPath) { $script:assemblyRoots += Join-Path $BannerlordPath 'bin\Win64_Shipping_Client' }
$resolver = [ResolveEventHandler] {
    param($sender, $eventArgs)
    $name = ([Reflection.AssemblyName]::new($eventArgs.Name)).Name + '.dll'
    foreach ($root in $script:assemblyRoots) {
        $path = Join-Path $root $name
        if ([IO.File]::Exists($path)) { return [Reflection.Assembly]::LoadFrom($path) }
    }
    return $null
}
[AppDomain]::CurrentDomain.add_AssemblyResolve($resolver)
[Reflection.Assembly]::Load('Newtonsoft.Json') | Out-Null
$client = [Reflection.Assembly]::LoadFrom($ClientAssembly)
$flags = [Reflection.BindingFlags]'Public,NonPublic,Static'
$common = $client.GetType('ReignBeta.Portraits.Integration.ReignSharedPortraitProduct', $true)
$resolve = $common.GetMethod('AuthoredCastKey', $flags)
$portable = $common.GetMethod('TryUsePackagedDerivatives', $flags)
$legacy = $common.GetMethod('IsLegacyTavernCopy', $flags)
$manifestType = $client.GetType('ReignPortraits.PortraitDerivativeManifestV2', $true)
function Admit([string]$Shared, [string]$Cast) {
    $folder = Join-Path $Shared $Cast
    $master = Join-Path $folder 'portrait.png'
    $manifest = [Newtonsoft.Json.JsonConvert]::DeserializeObject(
        [IO.File]::ReadAllText((Join-Path $folder '.portrait_derivatives.json')), $manifestType)
    return $portable.Invoke($null, [object[]]@($Shared.PSObject.BaseObject, $master.PSObject.BaseObject,
        $folder.PSObject.BaseObject, $manifest.PSObject.BaseObject))
}

$shared = Join-Path $Workspace 'ReignBeta\PortraitCache\_shared'
$inventoryPath = Join-Path (Split-Path -Parent $shared) 'shared-portrait-inventory.json'
$inventoryHash = Hash $inventoryPath
$inventory = Get-Content -Raw -LiteralPath $inventoryPath | ConvertFrom-Json
$cast = Get-Content -Raw -LiteralPath (Join-Path $Workspace 'ReignBeta\ModuleData\reign_tavern_cast.json') | ConvertFrom-Json
Require ($inventory.schema -ceq 'reign-shared-content-inventory-v1' -and $inventory.root -ceq '_shared') 'Incorrect shared inventory.'
$passed = 0
foreach ($town in $cast.Towns) {
    Progress ('verifying-' + $town.TownId)
    foreach ($person in $town.People) {
        $owned = $resolve.Invoke($null, [object[]]@([string]$person.Id, [int]0, $true, 'CharacterObject_1', 'CharacterObject_1'))
        $otherSave = $resolve.Invoke($null, [object[]]@([string]$person.Id, [int]0, $true, 'CharacterObject_2', 'CharacterObject_2'))
        Require ($owned -ceq $person.Id -and $otherSave -ceq $person.Id -and (Admit $shared $person.Id)) ('Shared cast unavailable: '+$person.Id)
        $passed++
    }
}
Require ($passed -eq 284) 'Incomplete original cast.'
$sample = [string]$cast.Towns[0].People[0].Id
Require ($null -eq $resolve.Invoke($null, [object[]]@($sample,[int]1,$true,'replacement','replacement'))) 'A replacement inherited the authored picture.'
Require ($null -eq $resolve.Invoke($null, [object[]]@($sample,[int]0,$true,'original','unrelated'))) 'A different hero inherited the authored picture.'
Require ($null -eq $resolve.Invoke($null, [object[]]@('reign_tavern_../wrong',[int]0,$true,'same','same'))) 'A malformed cast ID was admitted.'

Progress 'relocation-and-corruption'
$fixtureShared = Join-Path $scratch '_shared'
$fixtureFolder = Join-Path $fixtureShared $sample
[IO.Directory]::CreateDirectory($fixtureFolder) | Out-Null
$entries = @($inventory.files | Where-Object { $_.path.StartsWith($sample + '/', [StringComparison]::Ordinal) })
Require ($entries.Count -eq 6) 'Incomplete sample.'
foreach ($entry in $entries) {
    $from = Join-Path $shared ($entry.path.Replace('/','\'))
    $to = Join-Path $fixtureShared ($entry.path.Replace('/','\'))
    [IO.File]::Copy($from, $to)
    [IO.File]::SetLastWriteTimeUtc($to, [DateTime]::UtcNow.AddYears(2))
}
@{ schema = $inventory.schema; root = $inventory.root; files = $entries } | ConvertTo-Json -Depth 5 |
    Set-Content -Encoding UTF8 -LiteralPath (Join-Path $scratch 'shared-portrait-inventory.json')
Require (Admit $fixtureShared $sample) 'Relocation or timestamps rejected an unchanged shared portrait.'
$corruption = 0
foreach ($name in @('portrait.png','thumbnail.png','.portrait_derivatives.json')) {
    $path = Join-Path $fixtureFolder $name
    $bytes = [IO.File]::ReadAllBytes($path)
    $changed = [byte[]]$bytes.Clone()
    if ($name -eq '.portrait_derivatives.json') {
        $content = [Text.Encoding]::UTF8.GetString($bytes)
        $ticks = [regex]::Match($content, '"SourceLastWriteUtcTicks"\s*:\s*(\d+)').Groups[1]
        Require $ticks.Success 'No timestamp digit to change in the derivative manifest.'
        $digitOffset = $ticks.Index + $ticks.Length - 1
        $changed = [Text.Encoding]::UTF8.GetBytes($content.Substring(0, $digitOffset) +
            $(if ($content[$digitOffset] -eq '0') { '1' } else { '0' }) + $content.Substring($digitOffset + 1))
        Require ($changed.Length -eq $bytes.Length) 'Manifest mutation must preserve file length.'
    } else {
        $changed[$changed.Length - 2] = [byte]($changed[$changed.Length - 2] -bxor 1)
    }
    [IO.File]::WriteAllBytes($path, $changed)
    Require (-not (Admit $fixtureShared $sample)) ("Shared inventory admitted corrupt bytes: $name")
    [IO.File]::WriteAllBytes($path, $bytes)
    $corruption++
}
$oldMaster = (Join-Path $fixtureFolder 'portrait.png').PSObject.BaseObject
$oldReceipt = Join-Path $fixtureFolder '.tavern_seed.json'
$oldHash = Hash $oldMaster
@{ schema='reign-tavern-portrait-seed-v1'; castId=$sample; heroStringId='original'; cacheKey='saved key'; campaignId='current'; masterSha256=$oldHash } |
    ConvertTo-Json | Set-Content -Encoding UTF8 -LiteralPath $oldReceipt
Require ($legacy.Invoke($null, [object[]]@($oldMaster,'saved key','current','original',$sample.PSObject.BaseObject,$true))) 'A verified legacy copy was not recognized.'
Require (-not $legacy.Invoke($null, [object[]]@($oldMaster,'saved key','other','original',$sample.PSObject.BaseObject,$true))) 'A receipt from another campaign was accepted.'
[IO.File]::WriteAllBytes($oldMaster, [byte[]]@(1,2,3))
Require (-not $legacy.Invoke($null, [object[]]@($oldMaster,'saved key','current','original',$sample.PSObject.BaseObject,$true))) 'An unrelated campaign master was classified as a shipped copy.'
Require ((Hash $inventoryPath) -ceq $inventoryHash) 'The shared source inventory was modified.'
@{ ok=$true; sharedCastsPassed=$passed; catalogTownCount=$cast.Towns.Count; relocatedTimestampCasePassed=$true;
   corruptionCasesRejected=$corruption; replacementIdentityRejected=$true; unrelatedMasterPreserved=$true;
   sharedInventoryUnchanged=$true; sharedInventorySha256=$inventoryHash; scratchRoot=$scratch } |
    ConvertTo-Json -Depth 5 | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $EvidenceDirectory 'report.json')

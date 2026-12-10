param(
    [Parameter(Mandatory = $true)][string]$ClientAssembly,
    [Parameter(Mandatory = $true)][string]$BannerlordPath,
    [Parameter(Mandatory = $true)][string]$EvidenceDirectory
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# Run only as a canonical test child. No game, campaigns, providers or services.
$probeRoot = [IO.Path]::GetFullPath($EvidenceDirectory)
$initialProgress = [IO.Path]::Combine($probeRoot, 'progress.json')
[IO.Directory]::CreateDirectory($probeRoot) | Out-Null
[IO.File]::WriteAllText($initialProgress, '{"stage":"script-entered"}')
$working = Join-Path $probeRoot 'sandbox\bin\Win64_Shipping_Client'
[IO.Directory]::CreateDirectory($working) | Out-Null
function Record-ProbeStage([string]$Stage) {
    [IO.File]::WriteAllText((Join-Path $probeRoot 'progress.json'),
        ([ordered]@{ stage = $Stage; utc = [DateTime]::UtcNow.ToString('o'); processId = $PID } | ConvertTo-Json -Compress))
}
Record-ProbeStage 'initializing'
Set-Location -LiteralPath $working
[Environment]::CurrentDirectory = $working
$clientPath = [IO.Path]::GetFullPath($ClientAssembly)
$gameBin = Join-Path $BannerlordPath 'bin\Win64_Shipping_Client'
$workshop = [IO.Path]::GetFullPath((Join-Path $BannerlordPath '..\..\workshop\content\261550'))
$script:probeAssemblyRoots = @(
    [IO.Path]::GetDirectoryName($clientPath), $gameBin,
    (Join-Path $BannerlordPath 'Modules\SandBox\bin\Win64_Shipping_Client'),
    (Join-Path $BannerlordPath 'Modules\Native\bin\Win64_Shipping_Client'),
    (Join-Path $BannerlordPath 'Modules\NavalDLC\bin\Win64_Shipping_Client'),
    (Join-Path $BannerlordPath 'Modules\Bannerlord.Harmony\bin\Win64_Shipping_Client'),
    (Join-Path $workshop '2859188632\bin\Win64_Shipping_Client'),
    (Join-Path $BannerlordPath 'Modules\Bannerlord.UIExtenderEx\bin\Win64_Shipping_Client'),
    (Join-Path $workshop '2859222409\bin\Win64_Shipping_Client'),
    (Join-Path $BannerlordPath 'Modules\Bannerlord.MBOptionScreen\bin\Win64_Shipping_Client'),
    (Join-Path $workshop '2859238197\bin\Win64_Shipping_Client')
)
$resolver = [ResolveEventHandler] {
    param($sender, $eventArgs)
    $file = ([Reflection.AssemblyName]::new($eventArgs.Name)).Name + '.dll'
    foreach ($directory in $script:probeAssemblyRoots) {
        $path = Join-Path $directory $file
        if ([IO.File]::Exists($path)) { return [Reflection.Assembly]::LoadFrom($path) }
    }
    return $null
}
[AppDomain]::CurrentDomain.add_AssemblyResolve($resolver)
function Require([bool]$Condition, [string]$Message) { if (!$Condition) { throw $Message } }
function Require-Exception([scriptblock]$Action, [type]$Expected) {
    try { & $Action | Out-Null }
    catch {
        $exception = $_.Exception
        while ($exception.InnerException) { $exception = $exception.InnerException }
        Require ($exception.GetType() -eq $Expected) ('Unexpected exception: ' + $exception)
        return
    }
    throw ('Expected exception was not thrown: ' + $Expected.FullName)
}
$flags = [Reflection.BindingFlags]'Public,NonPublic,Static,Instance'
Record-ProbeStage 'loading-assemblies'
$nativeInput = [Reflection.Assembly]::LoadFrom((Join-Path $gameBin 'TaleWorlds.InputSystem.dll'))
$sandbox = [Reflection.Assembly]::LoadFrom((Join-Path $BannerlordPath 'Modules\SandBox\bin\Win64_Shipping_Client\SandBox.GauntletUI.dll'))
$client = [Reflection.Assembly]::LoadFrom($clientPath)
Record-ProbeStage 'resolving-native-types'
$inputType = $nativeInput.GetType('TaleWorlds.InputSystem.InputContext', $true)
$keyType = $nativeInput.GetType('TaleWorlds.InputSystem.GameKey', $true)
$keysField = $inputType.GetField('_registeredGameKeys', $flags)
$downKeysField = $inputType.GetField('_downInputKeys', $flags)
$nativeRelease = $inputType.GetMethod('IsGameKeyReleased', [type[]]@([int]))
$nativePress = $inputType.GetMethod('IsGameKeyPressed', [type[]]@([int]))
$baseType = $sandbox.GetType('SandBox.GauntletUI.Map.GauntletMapBarGlobalLayer', $true)
$baseMethod = $baseType.GetMethod('HandlePanelSwitchingInput', $flags)
$mapScreenType = [type]::GetType('SandBox.View.Map.MapScreen, SandBox.View', $true)
$mapNavigation = $mapScreenType.GetMethod('TickNavigationInput', $flags)
$baseInstance = [Runtime.Serialization.FormatterServices]::GetUninitializedObject($baseType)
Record-ProbeStage 'reproducing-native-exception'
$empty = [Activator]::CreateInstance($inputType)
Require-Exception { $nativeRelease.Invoke($empty, [object[]]@(37)) } ([ArgumentOutOfRangeException])
Require-Exception { $baseMethod.Invoke($baseInstance, [object[]]@($empty)) } ([ArgumentOutOfRangeException])
$navalPath = Join-Path $BannerlordPath 'Modules\NavalDLC\bin\Win64_Shipping_Client\NavalDLC.GauntletUI.dll'
$navalMethod = $null
$navalInstance = $null
if ([IO.File]::Exists($navalPath)) {
    $naval = [Reflection.Assembly]::LoadFrom($navalPath)
    $navalType = $naval.GetType('NavalDLC.GauntletUI.Map.GauntletNavalMapBarGlobalLayer', $true)
    $navalMethod = $navalType.GetMethod('HandlePanelSwitchingInput', $flags)
    $navalInstance = [Runtime.Serialization.FormatterServices]::GetUninitializedObject($navalType)
    Require-Exception { $navalMethod.Invoke($navalInstance, [object[]]@($empty)) } ([ArgumentOutOfRangeException])
}
$patchType = $client.GetType('Reign.Client.Platform.Integration.ReignMapBarInputSafetyPatch', $true)
Record-ProbeStage 'applying-local-map-patch'
$apply = $patchType.GetMethod('Apply', $flags)
$unapply = $patchType.GetMethod('Unapply', $flags)
$safeRelease = $patchType.GetMethod('IsRegisteredGameKeyReleased', $flags)
$safePress = $patchType.GetMethod('IsRegisteredGameKeyPressed', $flags)
$beginFrame = $patchType.GetMethod('BeginInputFrame', $flags)
$recognizeChord = $patchType.GetMethod('IsCampaignShortcutPressed', $flags)
$claimPress = $patchType.GetMethod('ClaimCampaignShortcutPress', $flags)
$apply.Invoke($null, @()) | Out-Null
$apply.Invoke($null, @()) | Out-Null
$owner = 'com.bannerlordreign.reign.mapbar.input_safety'
Require (@([HarmonyLib.Harmony]::GetPatchInfo($baseMethod).Transpilers | Where-Object owner -eq $owner).Count -eq 1) 'Base patch missing or registered twice.'
Require (@([HarmonyLib.Harmony]::GetPatchInfo($mapNavigation).Transpilers | Where-Object owner -eq $owner).Count -eq 1) 'Map navigation press patch missing or registered twice.'
if ($navalMethod) {
    Require (@([HarmonyLib.Harmony]::GetPatchInfo($navalMethod).Transpilers | Where-Object owner -eq $owner).Count -eq 1) 'Naval patch missing or registered twice.'
}
$cases = 0
Record-ProbeStage 'checking-registered-keys'
try {
    foreach ($count in @(0, 1, 37, 38, 44, 45, 46, 70)) {
        foreach ($populated in @($false, $true)) {
            $input = [Activator]::CreateInstance($inputType)
            $keys = $keysField.GetValue($input)
            for ($i = 0; $i -lt $count; $i++) {
                $key = if ($populated) { [Runtime.Serialization.FormatterServices]::GetUninitializedObject($keyType) } else { $null }
                $keys.Add($key)
            }
            Require (!$baseMethod.Invoke($baseInstance, [object[]]@($input))) 'Base handler consumed an unpressed/missing key.'
            if ($navalMethod) { Require (!$navalMethod.Invoke($navalInstance, [object[]]@($input))) 'Naval handler consumed an unpressed/missing key.' }
            foreach ($id in @(-1, 0, 37, 38, 40, 41, 42, 43, 45, 70, [int]::MaxValue)) {
                Require (!$safeRelease.Invoke($null, [object[]]@($input, $id))) 'Guard consumed an unpressed/missing key.'
                $cases++
            }
            Require ([object]::ReferenceEquals($keys, $keysField.GetValue($input)) -and $keys.Count -eq $count) 'Guard mutated the key registration table.'
        }
    }
    Require (!$safeRelease.Invoke($null, [object[]]@($null, 37))) 'Null context was not rejected.'
    # A registered key must still call native release tracking, and unrelated
    # errors must remain visible rather than becoming a blanket exception catch.
    $valid = [Activator]::CreateInstance($inputType)
    $keysField.GetValue($valid).Add([Runtime.Serialization.FormatterServices]::GetUninitializedObject($keyType))
    Require ($nativeRelease.Invoke($valid, [object[]]@(0)) -eq $safeRelease.Invoke($null, [object[]]@($valid, 0))) 'Native release result changed.'
    $downKeysField.SetValue($valid, $null)
    Require-Exception { $safeRelease.Invoke($null, [object[]]@($valid, 0)) } ([NullReferenceException])

    Record-ProbeStage 'checking-campaign-shortcut-edges'
    Add-Type -TypeDefinition @'
using System;
using System.Reflection;
using System.Runtime.Remoting.Messaging;
using System.Runtime.Remoting.Proxies;

public sealed class MapBarInputFixture : RealProxy {
    public int Pressed = -1, Released = -1, Held = -1, Alt = -1, ExtraModifier = -1;
    public int ControllerPress = -1, ControllerRelease = -1;

    public MapBarInputFixture(Type contract) : base(contract) {}

    public override IMessage Invoke(IMessage message) {
        var call = (IMethodCallMessage)message;
        int key = call.ArgCount == 0 ? -2 : Convert.ToInt32(call.Args[0]);
        object result;
        switch (call.MethodName) {
            case "GetType": result = GetProxiedType(); break;
            case "IsKeyPressed": result = key == Pressed || key == ControllerPress; break;
            case "IsKeyReleased": result = key == Released || key == ControllerRelease; break;
            case "IsKeyDown": result = key == Held || key == Alt || key == ExtraModifier; break;
            case "GetClickKeys": result = Array.CreateInstance(((MethodInfo)call.MethodBase).ReturnType.GetElementType(), 0); break;
            default: throw new NotSupportedException(call.MethodName);
        }
        return new ReturnMessage(result, null, 0, call.LogicalCallContext, call);
    }
}
'@
    $fixture = [MapBarInputFixture]::new($nativeInput.GetType('TaleWorlds.InputSystem.IInputManager', $true))
    # The probe only needs key reads. Input.Initialize creates unrelated engine input state.
    $inputManagerField = $nativeInput.GetType('TaleWorlds.InputSystem.Input', $true).GetField('_inputManager', $flags)
    $inputManagerField.SetValue($null, $fixture.GetTransparentProxy())
    $inputKey = $nativeInput.GetType('TaleWorlds.InputSystem.InputKey', $true)
    $controller = [Enum]::Parse($inputKey, 'ControllerRDown')
    $alternate = [Enum]::Parse($inputKey, 'K')
    foreach ($entry in @(@('L', 41, 'LeftAlt'), @('P', 43, 'RightAlt'), @('M', 40, 'LeftAlt'))) {
        $key = [Enum]::Parse($inputKey, $entry[0])
        $id = [int]$entry[1]
        $alt = [int][Enum]::Parse($inputKey, $entry[2])
        $context = [Activator]::CreateInstance($inputType)
        $context.IsKeysAllowed = $true
        $registered = $keysField.GetValue($context)
        $bound = [Activator]::CreateInstance($keyType, [object[]]@($id, 'Fixture', 'Fixture', $key, $controller, 'Fixture'))
        $rebound = [Activator]::CreateInstance($keyType, [object[]]@($id, 'Fixture', 'Fixture', $alternate, $controller, 'Fixture'))
        for ($i = 0; $i -lt $id; $i++) { $registered.Add($null) }
        $registered.Add($bound)
        $down = $downKeysField.GetValue($context)
        $down.Add($bound.KeyboardKey)
        $down.Add($bound.ControllerKey)

        $fixture.Pressed = $fixture.Held = [int]$key
        $beginFrame.Invoke($null, @()) | Out-Null
        Require (!$recognizeChord.Invoke($null, [object[]]@($key))) 'Bare letter was detected as a Reign chord.'
        Require ($safePress.Invoke($null, [object[]]@($context, $id))) 'Bare native press was consumed.'
        $fixture.Pressed = $alt
        $fixture.Alt = $alt
        Require (!$recognizeChord.Invoke($null, [object[]]@($key))) 'Adding Alt to a held letter retroactively claimed it.'
        $fixture.Pressed = [int]$key
        $fixture.ExtraModifier = [int][Enum]::Parse($inputKey, 'LeftControl')
        Require (!$recognizeChord.Invoke($null, [object[]]@($key))) 'Control plus Alt was detected as a Reign chord.'
        $fixture.ExtraModifier = -1
        Require ($recognizeChord.Invoke($null, [object[]]@($key))) 'Alt and a fresh letter press did not form a chord.'
        Require ($safePress.Invoke($null, [object[]]@($context, $id))) 'An unclaimed chord outside the campaign was consumed.'
        $claimPress.Invoke($null, [object[]]@($key)) | Out-Null
        Require (!$safePress.Invoke($null, [object[]]@($context, $id))) 'Claimed chord also triggered native navigation press.'
        $fixture.ControllerPress = [int]$controller
        Require ($safePress.Invoke($null, [object[]]@($context, $id))) 'Independent controller press was consumed.'
        $fixture.ControllerPress = $fixture.Pressed = $fixture.Alt = -1
        $beginFrame.Invoke($null, @()) | Out-Null

        $fixture.Held = -1
        if ($entry[0] -eq 'P') { $fixture.Alt = $alt }
        $fixture.Released = [int]$key
        $beginFrame.Invoke($null, @()) | Out-Null
        Require (!$safeRelease.Invoke($null, [object[]]@($context, $id))) 'The claimed letter release leaked to the native binding.'
        Require (!$safeRelease.Invoke($null, [object[]]@($context, $id))) 'A repeated native read consumed the claimed release.'
        Require (!$baseMethod.Invoke($baseInstance, [object[]]@($context))) 'Base map bar handled the claimed letter release.'
        if ($navalMethod) {
            Require (!$navalMethod.Invoke($navalInstance, [object[]]@($context))) 'Naval map bar handled the claimed letter release.'
        }
        $fixture.ControllerRelease = [int]$controller
        Require ($safeRelease.Invoke($null, [object[]]@($context, $id))) 'Independent controller release was consumed.'
        $fixture.ControllerRelease = -1
        $registered[$id] = $rebound
        $down.Add($rebound.KeyboardKey)
        $fixture.Released = [int]$alternate
        Require ($safeRelease.Invoke($null, [object[]]@($context, $id))) 'Alternate keyboard binding for the same game key was consumed.'
        $registered[$id] = $bound

        $fixture.Released = $fixture.Alt = -1
        $fixture.Pressed = $fixture.Held = [int]$key
        Require ($safePress.Invoke($null, [object[]]@($context, $id))) 'A bare re-press before frame cleanup was consumed.'
        $beginFrame.Invoke($null, @()) | Out-Null
        $fixture.Pressed = $fixture.Held = -1
        $fixture.Released = [int]$key
        Require ($safeRelease.Invoke($null, [object[]]@($context, $id))) 'The following bare release was consumed.'
        $fixture.Released = -1
        $cases++
    }

    $behavior = $client.GetType('Reign.Client.WorldSimulation.Campaign.ReignSocialEventsCampaignBehavior', $true)
    Record-ProbeStage 'checking-map-screen-types'
    $mapCheck = $behavior.GetMethod('IsCampaignMapScreen', $flags)
    $inventory = $sandbox.GetType('SandBox.GauntletUI.GauntletInventoryScreen', $true)
    $social = $client.GetType('Reign.Client.WorldSimulation.UI.ReignSocialEventScreen', $true)
    Require ($mapCheck.Invoke($null, [object[]]@($mapScreenType))) 'Campaign map type rejected.'
    foreach ($screen in @($inventory, $social, $null)) {
        Require (!$mapCheck.Invoke($null, [object[]]@($screen))) 'A non-map screen was accepted for wilderness presentation.'
    }

    $recordType = $client.GetType('Reign.Client.Events.SocialEventRecord', $true)
    [Reflection.Assembly]::LoadFrom((Join-Path $gameBin 'Newtonsoft.Json.dll')) | Out-Null
    Record-ProbeStage 'checking-constructor-bypassed-social-and-wedding-records'
    $sessionType=$client.GetType('Reign.Client.WorldSimulation.Runtime.ReignSocialEventSession',$true)
    $vmType=$client.GetType('Reign.Client.WorldSimulation.UI.ReignSocialEventScreenVM',$true)
    $catalogType=$client.GetType('Reign.Client.WorldSimulation.Events.SocialEventTemplateCatalog',$true)
    $sessionConstructor=$sessionType.GetConstructor([Type[]]@($recordType))
    $vmConstructor=$vmType.GetConstructors()[0]
    $phaseSetter=$sessionType.GetProperty('CurrentPhaseIndex').GetSetMethod($true)
    $contextMethod=$sessionType.GetMethod('BuildSceneContextText',$flags)
    $socialCases=0;$weddingCases=0
    foreach($templateId in @('dance_aserai','feast_empire','fair_vlandia','wedding_aserai','wedding_empire')){
        $wedding=$templateId.StartsWith('wedding_')
        $customValues=[Collections.Generic.List[object]]::new();$customValues.Add($null)
        if($wedding){$customValues.Add('');$customValues.Add('Visiting kin share a second custom.')}
        foreach($customs in $customValues){
            $legacy=[Runtime.Serialization.FormatterServices]::GetUninitializedObject($recordType)
            Require ($null -eq $recordType.GetField('_weddingId',$flags).GetValue($legacy)) 'Fixture must bypass all record initializers.'
            Require ($legacy.WeddingId -eq '' -and $legacy.WeddingCustoms -eq '' -and !$legacy.IsWedding) 'Absent wedding metadata is not normalized.'
            Require ($null -eq $legacy.AttendeeHeroStringIds -and $null -eq $legacy.MovedHeroStringIds) 'Legacy nullable-list fixture is not constructor-bypassed.'
            $legacy.EventId='fixture_'+$templateId;$legacy.TemplateId=$templateId;$legacy.DisplayName='Retained '+$templateId
            $legacy.WeddingId=$(if($wedding){'fixture_wedding'}else{$null})
            $legacy.WeddingCustoms=$customs;$legacy.WeddingRosterCount=12
            $session=$sessionConstructor.Invoke([object[]]@($legacy))
            Require ($null -ne $legacy.AttendeeHeroStringIds -and $legacy.AttendeeHeroStringIds.Count -eq 0 -and $null -ne $legacy.MovedHeroStringIds -and $legacy.MovedHeroStringIds.Count -eq 0) 'Saved event collections were not normalized at the session boundary.'
            for($phase=0;$phase -lt $session.Template.Phases.Count;$phase++){
                $phaseSetter.Invoke($session,[object[]]@($phase))|Out-Null
                $vm=$null
                try {
                    $vm=$vmConstructor.Invoke([object[]]@($session,$null,$null,$null,$null,$true))
                    Require ($vm.EventTitle -eq $legacy.DisplayName) 'Saved event title changed.'
                    Require ($vm.PhaseTitle -eq $session.CurrentPhase.Title) 'Saved event phase changed.'
                    Require (![string]::IsNullOrEmpty($vm.EventImageId)) 'Saved event art identifier missing.'
                    Require ($vm.ApproachLabel -eq $(if($wedding){'Wedding actions'}else{'Wait Approach'})) 'Event approach classification changed.'
                    Require ($vm.LeaveEventLabel -eq $(if($wedding){'Leave ceremony'}else{'End Event'})) 'Event close classification changed.'
                    Require ($vm.NextPhaseLabel -eq $(if($wedding -and $phase -eq 2){'Conclude ceremony'}else{'Next Phase'})) 'Event phase label changed.'
                    $context=$contextMethod.Invoke($session,[object[]]@('Fixture calendar','Fixture settlement','Fixture host'))
                    Require ($context.Contains('pending marriage ceremony') -eq $wedding) 'Production scene context misclassified the event.'
                    if($wedding){
                        Require ($vm.PhaseStatus.Contains('Attendees 12')) 'Wedding roster count lost.'
                        Require ($vm.PhaseDescription.Contains('Visiting kin share a second custom.') -eq ($phase -eq 1 -and ![string]::IsNullOrEmpty($customs))) 'Optional wedding customs rendering changed.'
                        Require ($context.Contains('Visiting kin share a second custom.') -eq ![string]::IsNullOrEmpty($customs)) 'Wedding customs missing from scene context.'
                        $weddingCases++
                    }else{
                        Require ($vm.PhaseStatus.Contains('Attendees 0')) 'Absent saved attendee list was not handled safely.'
                        Require (!$vm.EventImageId.Contains('wedding_')) 'Tournament event selected wedding art.'
                        $socialCases++
                    }
                }finally{if($null -ne $vm){$vm.OnFinalize()}}
            }
            $serialized=[Newtonsoft.Json.JsonConvert]::SerializeObject($legacy)
            $legacyRoundTrip=[Newtonsoft.Json.JsonConvert]::DeserializeObject($serialized,$recordType)
            Require ($legacyRoundTrip.IsWedding -eq $wedding -and $legacyRoundTrip.WeddingCustoms -eq [string]$customs) 'Wedding metadata JSON contract changed.'
        }
    }
    # The catalog already supplies a valid fallback for retired template IDs.
    Require ($null -ne $catalogType.GetMethod('GetById').Invoke($null,[object[]]@('removed_fixture_template'))) 'Unknown event template lost its existing fallback.'
    Record-ProbeStage 'checking-unloaded-campaign-callbacks'
    $government=$client.GetType('Reign.Client.Government.UI.ReignGovernmentScreenManager',$true)
    $government.GetMethod('TryPresentPendingBusiness',$flags).Invoke($null,[object[]]@([single]1))|Out-Null
    $accordsType=$client.GetType('Reign.Client.Diplomacy.ClanAccords.ReignClanAccordsCampaignBehavior',$true)
    $unloadedAccords=[Runtime.Serialization.FormatterServices]::GetUninitializedObject($accordsType)
    $accordsType.GetMethod('OnHourlyTick',$flags).Invoke($unloadedAccords,@())|Out-Null
    Record-ProbeStage 'checking-pending-record-save-fields'
    $record = [Activator]::CreateInstance($recordType)
    $record.EventId = 'reign_wilderness_plain_probe'
    $record.IsGeneratedWildernessEvent = $true
    $record.StatusValue = 0
    $record.AnnouncementSent = $false
    $record.ExpiresDay = 10
    $record.GeneratedOpeningText = 'Retain this exact opening while the player stays in town.'
    $record.GeneratedInitiatorHeroStringId = 'probe_initiator';
    Require ($record.IsDeferredWildernessEvent -and $record.IsOpen(9999) -and !$record.HasTimedOut(9999)) 'Pending wilderness event expired in town.'
    [Reflection.Assembly]::LoadFrom((Join-Path $gameBin 'Newtonsoft.Json.dll')) | Out-Null
    $json = [Newtonsoft.Json.JsonConvert]::SerializeObject($record)
    $restored = [Newtonsoft.Json.JsonConvert]::DeserializeObject($json, $recordType)
    Require ($restored.IsDeferredWildernessEvent -and $restored.IsOpen(9999) -and !$restored.HasTimedOut(9999)) 'Managed pending-record round trip lost its state.'
    Require ($restored.GeneratedOpeningText -eq $record.GeneratedOpeningText) 'Round trip changed generated text.'
    Require ($restored.GeneratedInitiatorHeroStringId -eq $record.GeneratedInitiatorHeroStringId) 'Round trip lost the wilderness initiator.'
    $saved = @{}
    foreach ($field in $recordType.GetFields()) {
        $annotation = $field.GetCustomAttributesData() | Where-Object { $_.AttributeType.FullName -eq 'TaleWorlds.SaveSystem.SaveableFieldAttribute' } | Select-Object -First 1
        if ($null -ne $annotation) { $saved.Add($field.Name, [int]$annotation.ConstructorArguments[0].Value) }
    }
    Require ((($saved.Values | Sort-Object) -join ',') -eq ((1..35) -join ',')) 'Unexpected native social-event save field IDs.'
    Require ($saved['GeneratedInitiatorHeroStringId'] -eq 28) 'The wilderness initiator save field changed.'
    Require ($saved['TournamentParticipantHeroStringIds'] -eq 29) 'Tournament entrants must use the additive save field 29.'
    Require ($saved['TavernInvitationArrivalRolled'] -eq 30 -and $saved['TavernInvitationBreakRolled'] -eq 31 -and $saved['TavernInvitationAdmitted'] -eq 32) 'Tavern invitation state must use the additive fields 30 through 32.'
    Require ($saved['TavernInvitationProgress'] -eq 33 -and $saved['TavernInvitationRolledProgress'] -eq 34 -and $saved['TavernInvitationDeliveredHeroStringIds'] -eq 35) 'Progress and delivered workers must use the additive fields 33 through 35.'
    Require (!$record.TavernInvitationArrivalRolled -and !$record.TavernInvitationBreakRolled -and !$record.TavernInvitationAdmitted) 'An old or newly created record must start without an invitation.'
    foreach ($name in @('StatusValue', 'AnnouncementSent', 'IsGeneratedWildernessEvent', 'EventId', 'GeneratedOpeningText')) {
        Require ($saved.ContainsKey($name)) ('Pending state is missing a native save field: ' + $name)
    }
    $tournament = [Activator]::CreateInstance($recordType)
    $tournament.EventId = 'reign_tournament_after_town_probe'
    $tournament.TournamentParticipantHeroStringIds.Add('probe_entrant')
    $tournament.TavernInvitationArrivalRolled = $true
    $tournament.TavernInvitationBreakRolled = $true
    $tournament.TavernInvitationAdmitted = $true
    $restoredTournament = [Newtonsoft.Json.JsonConvert]::DeserializeObject([Newtonsoft.Json.JsonConvert]::SerializeObject($tournament), $recordType)
    Require ($restoredTournament.TournamentParticipantHeroStringIds.Count -eq 1 -and $restoredTournament.TournamentParticipantHeroStringIds[0] -eq 'probe_entrant') 'Round trip lost the confirmed tournament participant.'
    Require ($restoredTournament.TavernInvitationArrivalRolled -and $restoredTournament.TavernInvitationBreakRolled -and $restoredTournament.TavernInvitationAdmitted) 'Round trip lost the invitation state and could reroll on reopen.'
    $tournament.TavernInvitationAdmitted = $false
    $tournament.TavernInvitationProgress = 5
    $tournament.TavernInvitationRolledProgress = 4
    $tournament.TavernInvitationDeliveredHeroStringIds = [System.Collections.Generic.List[string]]@('probe_worker_a', 'probe_worker_b')
    $restoredTournament = [Newtonsoft.Json.JsonConvert]::DeserializeObject([Newtonsoft.Json.JsonConvert]::SerializeObject($tournament), $recordType)
    Require ($restoredTournament.TavernInvitationProgress -eq 5 -and $restoredTournament.TavernInvitationRolledProgress -eq 4) 'Round trip lost the pending invitation opportunity or its last recorded roll.'
    Require (($restoredTournament.TavernInvitationDeliveredHeroStringIds -join ',') -eq 'probe_worker_a,probe_worker_b') 'Round trip lost the two workers who delivered invitations.'
    foreach ($state in @(1, 2, 3)) {
        $restored.StatusValue = $state
        Require (!$restored.IsDeferredWildernessEvent) 'An attended/resolved event would be reopened.'
    }
    $restored.StatusValue = 0
    $restored.EventId = 'reign_event_town_probe'
    $restored.IsGeneratedWildernessEvent = $false
    Require (!$restored.IsOpen(9999) -and $restored.HasTimedOut(9999)) 'Ordinary town-event expiry changed.'
} finally {
    Record-ProbeStage 'removing-local-map-patch'
    $unapply.Invoke($null, @()) | Out-Null
}
Require-Exception { $baseMethod.Invoke($baseInstance, [object[]]@($empty)) } ([ArgumentOutOfRangeException])
if ($navalMethod) { Require-Exception { $navalMethod.Invoke($navalInstance, [object[]]@($empty)) } ([ArgumentOutOfRangeException]) }
Require ([HarmonyLib.Harmony]::GetPatchInfo($nativeRelease) -eq $null) 'Global InputContext release method was patched.'
Require ([HarmonyLib.Harmony]::GetPatchInfo($nativePress) -eq $null) 'Global InputContext press method was patched.'
$remainingNavigationPatches = [HarmonyLib.Harmony]::GetPatchInfo($mapNavigation)
Require ($null -eq $remainingNavigationPatches -or @($remainingNavigationPatches.Transpilers | Where-Object owner -eq $owner).Count -eq 0) 'Local map navigation press patch was not removed.'
Record-ProbeStage 'writing-report'
[ordered]@{
    schema = 'reign-mapbar-input-probe-v1'; ok = $true
    nativeExceptionReproduced = $true; baseMapBarPassed = $true
    navalMapBarPassed = ($null -ne $navalMethod); guardedLookupCases = $cases
    pendingRoundTripPassed = $true; nativeSaveFieldContractPassed = $true
    legacySocialInitializationCases = $socialCases; legacyWeddingInitializationCases = $weddingCases
    constructorBypassedSceneContextPassed = $true; unloadedCampaignCallbacksPassed = $true
    clientSha256 = (Get-FileHash -LiteralPath $clientPath -Algorithm SHA256).Hash
    inputAssemblySha256 = (Get-FileHash -LiteralPath $nativeInput.Location -Algorithm SHA256).Hash
    sandboxAssemblySha256 = (Get-FileHash -LiteralPath $sandbox.Location -Algorithm SHA256).Hash
    limitations = 'Managed assembly behavior and record serialization only; no rendered native UI or real Bannerlord save/load acceptance.'
} | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $probeRoot 'report.json') -Encoding UTF8
Write-Output ('Map-bar input probe passed; ' + $cases + ' guarded lookups; evidence: ' + $probeRoot)

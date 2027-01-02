using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;

namespace MirrorPulse.Core.Tests;

[TestClass]
public sealed class DeferredP079GateTests
{
    [TestMethod]
    public async Task S06BudgetExcludesOnlyTheNineDeferredTransferExecutionsAndRetainsLegacyAndOtherScopes()
    {
        string repository = TestRepository.FindRepositoryRoot();
        string script = """
            param([string]$Repository)
            $ErrorActionPreference='Stop'
            . (Join-Path $Repository 'eng/namespace-nonadmin-controller.ps1')
            $catalog=Get-Content (Join-Path $Repository 'eng/test-suites.json') -Raw|ConvertFrom-Json
            $inheritanceProbe='MirrorPulse.CloudFiles.CfSharp.Tests.MirrorPulseNamespacePermissionPolicyTests.UnmodifiedParentPredictsBothFileAndDirectoryInheritance'
            if(@($catalog.required.namespace|Where-Object {$_ -ceq $inheritanceProbe}).Count -ne 1){throw 'Missing independent inheritance probe.'}
            # These later recovery rows stay in S06. Retain this test's earlier
            # selection so its exact nine-execution P079 difference cannot drift.
            $fileTransferPrefix='MirrorPulse.CloudFiles.CfSharp.Tests.MirrorPulseWindowsNamespacePermissionLeaseTests.'
            $fileTransferRecovery=@('NativeHostTransferAuditsBothRootsBeforeResumingOriginalFileCopy',
                'NativeHostTransferDeletesOriginalRemoteSourceAfterBothRootAudits',
                'NativeHostTransferPreservesRecreatedAcceptedSourceAndBothFencesAfterRootAudits',
                'NativeHostTransferCompletesOriginalClaimAfterBothRootAudits',
                'NativeHostTransferRetiresAndAcknowledgesOriginalAfterPublishedTargetRoleHandoff',
                'NativeHostTransferPublishesOnlyUnchangedRegisteredTargetAfterRoleHandoff',
                'NativeHostTransferPublishesObservedTargetAfterRoleHandoff',
                'NativeHostTransferReactivatesSelectedTargetBeforeFirstSdkPreparationAcrossRoles',
                'NativeHostTransferRetiresLocalOnlySourceAfterVerifyingItsRemoteAbsence',
                'NativeHostTransferAcknowledgesOriginalAfterSettledSourceRoleHandoff',
                'NativeHostTransferResumesInterruptedSourceRetirementAcrossRoles',
                'NativeHostTransferCompletesRecreatedAcceptedSourceAfterBothRootAudits')|ForEach-Object {$fileTransferPrefix+$_}
            foreach($method in $fileTransferRecovery){
                if(@($catalog.required.namespace|Where-Object {$_ -ceq $method}).Count -ne 1 -or
                   @($catalog.required.native|Where-Object {$_ -ceq $method}).Count -ne 1 -or
                   @($catalog.required.deferredP079|Where-Object {$_ -ceq $method}).Count -ne 0){throw 'Recovered cross-instance transfer methods must remain in S06.'}
            }
            $catalog.required.namespace=@($catalog.required.namespace|Where-Object {$_ -cnotin $fileTransferRecovery})
            $catalog.required.native=@($catalog.required.native|Where-Object {$_ -cnotin $fileTransferRecovery})
            # Recovery through a public creation receipt has its own fresh-user suite.
            # It adds native coverage without changing the historical namespace envelope.
            $creationMethods=@('NativeHostTransferRecoversOriginalCreationBeforeFirstObservationAcrossRoles',
                'NativeHostTransferRetainsUncommittedCreationWithoutAdoptingCurrentPathAcrossRoles',
                'NativeHostTransferRejectsIdentityMatchedReplacementOfOriginalCreationAcrossRoles',
                'NativeHostTransferResumesFirstSdkCreationAfterTheProductStartUnderTheSameRole')|ForEach-Object {$fileTransferPrefix+$_}
            foreach($method in $creationMethods){
                if(@($catalog.required.native|Where-Object {$_ -ceq $method}).Count -ne 1 -or
                   @($catalog.required.fileTransferRecovery|Where-Object {$_ -ceq $method}).Count -ne 1 -or
                   @($catalog.required.namespace|Where-Object {$_ -ceq $method}).Count -ne 0 -or
                   @($catalog.required.deferredP079|Where-Object {$_ -ceq $method}).Count -ne 0){
                    throw 'Original creation recovery must retain its dedicated native and fresh-user selections.'
                }
            }
            $creation=[string]$creationMethods[0]
            if(@($catalog.requiredCases.$creation).Count -ne 2){throw 'Both original committed creation cases must remain required.'}
            $creationRecovery=@($catalog.required.fileTransferRecovery)
            $priorRecovery=@($creationRecovery|Where-Object {$_ -cnotin $creationMethods})
            $creationBudget=Get-OrdinaryUserNamespaceBudgetMilliseconds -TestCount $creationRecovery.Count -TestNames $creationRecovery -Scope S06
            $priorBudget=Get-OrdinaryUserNamespaceBudgetMilliseconds -TestCount $priorRecovery.Count -TestNames $priorRecovery -Scope S06
            if($creationBudget -ne $priorBudget+225000){throw 'The five original creation cases must retain their independent 45-second deadlines.'}
            $catalog.required.native=@($catalog.required.native|Where-Object {$_ -cnotin $creationMethods})
            $activeReplacement=$fileTransferPrefix+'NativeActiveReplacementRecoversPreparedOriginalAcrossHostRoles'
            $reenabledRemoteMove='MirrorPulse.CloudFiles.CfSharp.Tests.MirrorPulseJournalUploadSourceTests.NativeReenabledRootPreservesOfflineEditsWhenTheOriginalRemoteAddressWasMoved'
            $catalog.required.namespace=@($catalog.required.namespace|Where-Object {$_ -cnotin @($activeReplacement,$reenabledRemoteMove,$inheritanceProbe)})
            $catalog.required.native=@($catalog.required.native|Where-Object {$_ -cnotin @($activeReplacement,$reenabledRemoteMove)})
            $retirement=$fileTransferPrefix+'NativeInterruptedControlledSubtreeRetirementUsesOriginalLeafAcrossHostRoles'
            if(@($catalog.required.native|Where-Object {$_ -ceq $retirement}).Count -ne 1 -or
               @($catalog.requiredCases.$retirement).Count -ne 3){throw 'Require all three native retirement recovery boundaries.'}
            $retirementAudit=$fileTransferPrefix+'NativeActiveSubtreeRetirementResumesItsAuditBeforeReopeningTheRoot'
            if(@($catalog.required.native|Where-Object {$_ -ceq $retirementAudit}).Count -ne 1){throw 'Require the original active-root retirement audit restart.'}
            $catalog.required.native=@($catalog.required.native|Where-Object {$_ -cnotin @($retirement,$retirementAudit)})
            # Retain this original transfer selection. Root execution rows have their
            # own exact ninety-second deadlines in NamespaceNonAdminControllerTests.
            $unsealedRootExecutions=@(
                'MirrorPulse.CloudFiles.CfSharp.Tests.MirrorPulseWindowsNamespacePermissionLeaseTests.NativePublicRuntimeExecutesUnsealedBornRootLabelAcrossDisposedRoles',
                'MirrorPulse.CloudFiles.CfSharp.Tests.MirrorPulseWindowsNamespacePermissionLeaseTests.NativePublicRuntimeExecutesUnsealedCapturedRootLabelAcrossDisposedRoles'
            )
            $catalog.required.namespace=@($catalog.required.namespace|Where-Object {$_ -cnotin $unsealedRootExecutions})
            $catalog.required.native=@($catalog.required.native|Where-Object {$_ -cnotin $unsealedRootExecutions})
            # The new directory cohort owns a separate exact fourteen-execution budget.
            $directoryPrefix='MirrorPulse.CloudFiles.CfSharp.Tests.MirrorPulseWindowsNamespacePermissionLeaseTests.'
            $directories=@('NativeDirectoryConfirmationRetainsOriginalBindingAndTypedIdentityAcrossOwners',
                'NativeProductionDirectoryGroupSettlesOriginalCreateMoveOrRetirementAcrossOwners',
                'NativeProductionDirectoryGroupRereadsRealLateChildOriginalsBeforeDispatchAcrossOwners',
                'NativeProductionDirectoryAbsencePreservesALaterBackendFileOrDirectoryAcrossOwners',
                'NativeProductionDirectoryGroupRecoversAcceptedEffectsBeforeOriginalAckAcrossFreshRoles')|ForEach-Object {$directoryPrefix+$_}
            $catalog.required.namespace=@($catalog.required.namespace|Where-Object {$_ -cnotin $directories})
            $catalog.required.native=@($catalog.required.native|Where-Object {$_ -cnotin $directories})
            # This historical budget predates the separate controlled-directory Move
            # boundary. Require its exact native selection before retaining the old scope.
            $controlledMoves=@('NativeControlledNonemptyDirectoryMoveCharacterizesItsOriginalJournalAcrossRuntimeOwners',
                'NativeProtectedBirthDirectoryMoveRecoversItsOriginalProjectionAcrossRuntimeOwners')|ForEach-Object {$directoryPrefix+$_}
            foreach($controlledMove in $controlledMoves){
                if(@($catalog.required.native|Where-Object {$_ -ceq $controlledMove}).Count -ne 1 -or
                   @($catalog.required.namespace|Where-Object {$_ -ceq $controlledMove}).Count -ne 0){throw 'Each controlled Move must retain its explicit native selection.'}
                $moveSelection=@(1..108|ForEach-Object {'Fixture.Case'+$_})+@($controlledMove)
                $moveBaseline=Get-OrdinaryUserNamespaceBudgetMilliseconds -TestCount 109
                if((Get-OrdinaryUserNamespaceBudgetMilliseconds -TestCount 109 -TestNames $moveSelection -Scope S06) -ne $moveBaseline+75000 -or
                   (Get-OrdinaryUserNamespaceBudgetMilliseconds -TestCount 109 -TestNames $moveSelection) -ne $moveBaseline+75000){throw 'Each controlled Move must retain its complete ninety-second deadline in both scopes.'}
            }
            $catalog.required.native=@($catalog.required.native|Where-Object {$_ -cnotin $controlledMoves})
            # Preserve the historical selection below; the new explicit-rescan boundary has its own exact gate.
            $catalog.required.namespace=@($catalog.required.namespace|Where-Object {$_ -cne 'MirrorPulse.CloudFiles.CfSharp.Tests.MirrorPulseJournalUploadSourceTests.NativeProductionPumpSettlesOriginalJournalBeforeAnExplicitRescanAcrossOwners'})
            $catalog.required.native=@($catalog.required.native|Where-Object {$_ -cne 'MirrorPulse.CloudFiles.CfSharp.Tests.MirrorPulseJournalUploadSourceTests.NativeProductionPumpSettlesOriginalJournalBeforeAnExplicitRescanAcrossOwners'})
            $catalog.allowSkipped=@($catalog.allowSkipped|Where-Object {$_ -cne 'MirrorPulse.CloudFiles.CfSharp.Tests.MirrorPulseJournalUploadSourceTests.NativeProductionPumpSettlesOriginalJournalBeforeAnExplicitRescanAcrossOwners'})
            # The same-item attribute control adds one required native execution to P082.
            $metadataWrite='MirrorPulse.CloudFiles.CfSharp.Tests.MirrorPulseRemoteEchoIntegrationTests.NativeRemoteMetadataApplicationPreservesImmediateLocalAttributeWrite'
            if(@($catalog.required.native|Where-Object {$_ -ceq $metadataWrite}).Count -ne 1 -or
               @($catalog.required.namespace|Where-Object {$_ -ceq $metadataWrite}).Count -ne 0 -or
               @($catalog.required.deferredP079|Where-Object {$_ -ceq $metadataWrite}).Count -ne 0){throw 'The P082 attribute control belongs only to the required native gate.'}
            $catalog.required.native=@($catalog.required.native|Where-Object {$_ -cne $metadataWrite})
            $keepRemotePrefix='MirrorPulse.CloudFiles.CfSharp.Tests.MirrorPulseWindowsNamespacePermissionLeaseTests.'
            # The isolated retired generation case has its own directory journal budget.
            $retiredGeneration='MirrorPulse.CloudFiles.CfSharp.Tests.MirrorPulseFullRescanPolicyTests.NativeFullRescanPreservesARetiredPathAndItsSuccessor'
            if(@($catalog.required.native|Where-Object {$_ -ceq $retiredGeneration}).Count -ne 1 -or
               @($catalog.required.namespace|Where-Object {$_ -ceq $retiredGeneration}).Count -ne 0 -or
               @($catalog.required.deferredP079|Where-Object {$_ -ceq $retiredGeneration}).Count -ne 0){throw 'The isolated retired generation case must retain its native scope.'}
            $catalog.required.native=@($catalog.required.native|Where-Object {$_ -cne $retiredGeneration})
            # S07 metadata recovery belongs to native and remoteSync, outside the historical S06 budget.
            $metadataRecovery=$keepRemotePrefix+'NativeOriginalRemoteMetadataUpdatesRetainResidentBytesAcrossOwners'
            foreach($suite in @('native','remoteSync')){
                if(@($catalog.required.$suite|Where-Object {$_ -ceq $metadataRecovery}).Count -ne 1){
                    throw "The S07 metadata recovery must remain in the $suite gate."
                }
            }
            $catalog.required.native=@($catalog.required.native|Where-Object {$_ -cne $metadataRecovery})
            # Keep this original transfer/deferred-scope budget unchanged. The new
            # Delete recovery cases have independent selection and deadline checks.
            $deleteRecovery=@(
                'NativeMissingOriginalRemoteDeleteRetainsActualSdkConflictWithoutInventingMemberRetirementAcrossOwners',
                'NativeMiddleMissingRemoteDeleteSettlesOriginalRejectionBeforeLaterSdkEntryAndCursorAcrossOwners',
                'NativeMissingRemoteDeleteRecoversOriginalAdmissionBeforeSdkAcrossFreshRoles',
                'NativeMissingRemoteDeleteRecoversActualSdkConflictBeforeProductResultAcrossFreshRoles',
                'NativeDefaultRuntimeRecoversReceivedMissingDeleteBeforeNewRoleAuditWithoutAcknowledgingLocalContentOriginals',
                'NativeDefaultRuntimePublishesActualMissingDeleteConflictAndCursorAcrossFreshRolesWithoutChangingLocalOriginals',
                'NativeCfSharpPreservingDeleteCharacterizesItsActualLocalTombstoneBeforeAndAfterConsumerAcknowledgement',
                'NativeLocalTombstoneDeleteReconciliationPublishesOnlyItsOriginalConflictAcrossOwners',
                'NativeLocalTombstoneDeleteRecoversOriginalAdmissionAcrossFreshRoles',
                'NativeLocalTombstoneDeleteRecoversActualSdkReceiptAcrossFreshRoles',
                'NativeGroupLocalRemovalRecoversAfterOriginalAcknowledgement',
                'NativeGroupRemoteDeletionKeepsUnverifiedOfflineOutcomePending'
            )|ForEach-Object {$keepRemotePrefix+$_}
            $catalog.required.namespace=@($catalog.required.namespace|Where-Object {$_ -cnotin $deleteRecovery})
            $catalog.required.native=@($catalog.required.native|Where-Object {$_ -cnotin $deleteRecovery})
            $keepRemote=@('NativeKeepRemoteFirstSealRequiresTheOriginalFileAndJournalAndReplaysWithoutWriting',
                'NativeKeepRemoteResidentByteCopyRetainsPlaceholderAndOriginalJournal',
                'NativeKeepRemoteResidentWriterKeepsItsWriteAndCompletionFactsAcrossRetry',
                'NativeKeepRemoteResidentWriterPreservesChangedLocalBytesBeforeItsFirstWrite',
                'NativeKeepRemoteConfirmationRetainsOriginalAttemptsAndRecoversLostSdkReturns',
                'NativeKeepRemoteAcknowledgementRecoversLostSdkReturnAndPreservesLaterEdit',
                'NativeKeepRemoteIndependentRuntimeSettlesOriginalCommandBeforeReadmission',
                'NativeKeepRemoteDefaultCommandResumesFirstPermissionIntentBeforeRootAudit',
                'NativeKeepRemoteCurrentRoleRestoresItsRegisteredInheritedDescriptor',
                'NativeKeepRemoteAfterAcknowledgedMoveRetainsItsPrefixAndSettlesTheOriginalJournal',
                'NativeKeepRemoteControlledCreatePreservesItsAbsentBaselineAndAllOriginalJournalEffects',
                'NativeKeepRemoteNewRoleResumesOriginalWriteAndConfirmsSelectedBytes',
                'NativeKeepRemoteRestorationRetainsActualAccessResultsAndPreservesOrdinaryLaterEdits',
                'NativeKeepRemoteRoleHandoffRecoversLostReadbackWithoutReapplyingContent',
                'NativeKeepRemoteUploadPumpResumesAcceptedCommandAfterRootAudit',
                'NativeKeepRemoteCfSharpAccessOnlyPreservesOriginalJournalAndRealSameLengthWrite')|ForEach-Object {$keepRemotePrefix+$_}
            $disabledCreation=$keepRemotePrefix+'NativeDisabledRootControlledCreationRetainsFilesDirectoriesAndOriginalsAcrossOwnersWithoutDispatch'
            $disabledCreationRole='MirrorPulse.CloudFiles.CfSharp.Tests.MirrorPulseWindowsNamespacePermissionLeaseTests.NativeDisabledRootControlledCreationRetainsFilesDirectoriesAndOriginalsAcrossFreshRolesWithoutDispatch'
            $disabledMove='MirrorPulse.CloudFiles.CfSharp.Tests.MirrorPulseWindowsNamespacePermissionLeaseTests.NativeDisabledRootControlledMoveRetainsFilesDirectoriesAndOriginalsAcrossFreshRolesWithoutDispatch'
            $disabledRetirement='MirrorPulse.CloudFiles.CfSharp.Tests.MirrorPulseWindowsNamespacePermissionLeaseTests.NativeDisabledRootControlledRetirementRetainsOriginalJournalAcrossFreshRolesWithoutDispatch'
            $disabledReplacement='MirrorPulse.CloudFiles.CfSharp.Tests.MirrorPulseWindowsNamespacePermissionLeaseTests.NativeDisabledRootControlledReplacementRetainsBytesBackupAndJournalAcrossFreshRolesWithoutDispatch'
            $residentReplacement=$keepRemotePrefix+'NativeResidentInSyncReplacementRetainsOriginalBytesJournalAndDirtyContentWithoutSourceCalls'
            # These post-S06 methods are independently budgeted in the current controller.
            $shell=@(
                'MirrorPulse.CloudFiles.CfSharp.Tests.MirrorPulseManagedRootNamespaceTests.NativeChildFileShellOperations',
                'MirrorPulse.CloudFiles.CfSharp.Tests.MirrorPulseWindowsNamespacePermissionLeaseTests.NativeDiscoveryRetainsTheOriginalFileAcrossRestartAndRejectsRemoteCollisions'
            )
            foreach($method in $shell){
                if(@($catalog.required.namespace|Where-Object {$_ -ceq $method}).Count -ne 1 -or
                   @($catalog.required.native|Where-Object {$_ -ceq $method}).Count -ne 1 -or
                   $method -cin $catalog.required.deferredP079){throw 'Missing or deferred shell coverage.'}
            }
            $catalog.required.namespace=@($catalog.required.namespace|Where-Object {$_ -cnotin $shell})
            $catalog.required.native=@($catalog.required.native|Where-Object {$_ -cnotin $shell})
            $names=@($catalog.required.namespace | Where-Object {$_ -cnotin $keepRemote -and $_ -cne $disabledCreation -and $_ -cne $disabledCreationRole -and $_ -cne $disabledMove -and $_ -cne $disabledRetirement -and $_ -cne $disabledReplacement -and $_ -cne $residentReplacement})
            if($names.Count -ne 125 -or @($catalog.required.native|Where-Object {$_ -cnotin $keepRemote -and $_ -cne $disabledCreation -and $_ -cne $disabledCreationRole -and $_ -cne $disabledMove -and $_ -cne $disabledRetirement -and $_ -cne $disabledReplacement -and $_ -cne $residentReplacement}).Count -ne 150 -or @($catalog.required.deferredP079).Count -ne 5){throw 'Required scope names changed.'}
            # Keep this historical envelope independent of the replacement writer's current owner windows.
            $writer=$keepRemotePrefix+'NativeReplacementContentWriterRetainsFirstBackupAndDirtyCopyAcrossBothObjectStarts'
            $names=@($names|ForEach-Object {if($_ -ceq $writer){'Fixture.HistoricalReplacementWriter'}else{$_}})
            if((Get-OrdinaryUserNamespaceBudgetMilliseconds -TestCount 125 -TestNames $names -Scope S06) -ne 5375000 -or
               (Get-OrdinaryUserNamespaceStepTimeoutMinutes -TestCount 125 -TestNames $names -Scope S06) -ne 95 -or
               (Get-OrdinaryUserNamespaceBudgetMilliseconds -TestCount 125 -TestNames $names) -ne 5780000 -or
               (Get-OrdinaryUserNamespaceStepTimeoutMinutes -TestCount 125 -TestNames $names) -ne 102){throw 'Selected or retained deadlines changed.'}
            $create=$keepRemotePrefix+'NativeKeepRemoteControlledCreatePreservesItsAbsentBaselineAndAllOriginalJournalEffects'
            if(@($catalog.required.namespace|Where-Object {$_ -ceq $create}).Count -ne 1 -or
               @($catalog.required.native|Where-Object {$_ -ceq $create}).Count -ne 1 -or
               (Get-OrdinaryUserNamespaceBudgetMilliseconds -TestCount 126 -TestNames @($names+$create) -Scope S06) -ne 5440000 -or
               (Get-OrdinaryUserNamespaceBudgetMilliseconds -TestCount 126 -TestNames @($names+$create)) -ne 5845000){throw 'The new Create must add only its one65-second execution in both retained scopes.'}
            if(@($catalog.required.namespace|Where-Object {$_ -ceq $disabledCreation}).Count -ne 1 -or
               @($catalog.required.native|Where-Object {$_ -ceq $disabledCreation}).Count -ne 1 -or
               (Get-OrdinaryUserNamespaceBudgetMilliseconds -TestCount 126 -TestNames @($names+$disabledCreation) -Scope S06) -ne 5440000 -or
               (Get-OrdinaryUserNamespaceBudgetMilliseconds -TestCount 126 -TestNames @($names+$disabledCreation)) -ne 5845000){throw 'The independent disabled creation must retain every original deferred scope and add only65seconds.'}
            if(@($catalog.required.namespace|Where-Object {$_ -ceq $disabledCreationRole}).Count -ne 1 -or
               @($catalog.required.native|Where-Object {$_ -ceq $disabledCreationRole}).Count -ne 1 -or
               (Get-OrdinaryUserNamespaceBudgetMilliseconds -TestCount 126 -TestNames @($names+$disabledCreationRole) -Scope S06) -ne 5440000 -or
               (Get-OrdinaryUserNamespaceBudgetMilliseconds -TestCount 126 -TestNames @($names+$disabledCreationRole)) -ne 5845000){throw 'The independent fresh-role creation must retain all original deferred deadlines and add only65seconds.'}
            if(@($catalog.required.namespace|Where-Object {$_ -ceq $disabledMove}).Count -ne 1 -or
               @($catalog.required.native|Where-Object {$_ -ceq $disabledMove}).Count -ne 1 -or
               (Get-OrdinaryUserNamespaceBudgetMilliseconds -TestCount 126 -TestNames @($names+$disabledMove) -Scope S06) -ne 5440000 -or
               (Get-OrdinaryUserNamespaceBudgetMilliseconds -TestCount 126 -TestNames @($names+$disabledMove)) -ne 5845000){throw 'The disabled controlled move must retain all original deferred deadlines and add only65seconds.'}
            if(@($catalog.required.namespace|Where-Object {$_ -ceq $disabledRetirement}).Count -ne 1 -or
               @($catalog.required.native|Where-Object {$_ -ceq $disabledRetirement}).Count -ne 1 -or
               (Get-OrdinaryUserNamespaceBudgetMilliseconds -TestCount 126 -TestNames @($names+$disabledRetirement) -Scope S06) -ne 5440000 -or
               (Get-OrdinaryUserNamespaceBudgetMilliseconds -TestCount 126 -TestNames @($names+$disabledRetirement)) -ne 5845000){throw 'The explicit disabled retirement must retain all original deferred deadlines and add only65seconds.'}
            if(@($catalog.required.namespace|Where-Object {$_ -ceq $disabledReplacement}).Count -ne 1 -or
               @($catalog.required.native|Where-Object {$_ -ceq $disabledReplacement}).Count -ne 1 -or
               (Get-OrdinaryUserNamespaceBudgetMilliseconds -TestCount 126 -TestNames @($names+$disabledReplacement) -Scope S06) -ne 5440000 -or
               (Get-OrdinaryUserNamespaceBudgetMilliseconds -TestCount 126 -TestNames @($names+$disabledReplacement)) -ne 5845000){throw 'The disabled replacement must retain all original deferred deadlines and add only65seconds.'}
            if(@($catalog.required.namespace|Where-Object {$_ -ceq $residentReplacement}).Count -ne 1 -or
               @($catalog.required.native|Where-Object {$_ -ceq $residentReplacement}).Count -ne 1 -or
               @($catalog.requiredCases.$residentReplacement).Count -ne 2 -or
               (Get-OrdinaryUserNamespaceBudgetMilliseconds -TestCount 126 -TestNames @($names+$residentReplacement) -Scope S06) -ne 5465000 -or
               (Get-OrdinaryUserNamespaceBudgetMilliseconds -TestCount 126 -TestNames @($names+$residentReplacement)) -ne 5870000){throw 'Both resident identity starts must retain their independent45-second deadlines without changing deferred transfer scope.'}
            $prefix='MirrorPulse.CloudFiles.CfSharp.Tests.MirrorPulseWindowsNamespacePermissionLeaseTests.'
            $methods=@{
                NativeHostTransferRetainsSourceAndBothFencesAfterOriginalCopyAndWholeTargetVerification=1
                NativeHostTransferDeletesOnlyOriginalRemoteSourceWhileRetainingGuardedLocalBytes=1
                NativeHostTransferRetiresOriginalSourceThroughTheSdkAndKeepsPrivateBytesAndBothFences=1
                NativeHostTransferSourceRetirementResumesOriginalNativeAndReceiptBoundariesAcrossStoreOwners=5
                NativeHostTransferAcknowledgesOriginalClaimAndRecoversSdkReturnBeforeReceiptAcrossStoreOwners=1
            }
            $baseline=Get-OrdinaryUserNamespaceBudgetMilliseconds -TestCount 109
            foreach($method in $methods.Keys){
                $selection=@(1..108|ForEach-Object {'Fixture.Case'+$_})+@($prefix+$method)
                $selected=Get-OrdinaryUserNamespaceBudgetMilliseconds -TestCount 109 -TestNames $selection -Scope S06
                $legacy=Get-OrdinaryUserNamespaceBudgetMilliseconds -TestCount 109 -TestNames $selection
                if($selected -ne $baseline-15000+$methods[$method]*45000 -or
                   $legacy -ne $baseline-15000+2*$methods[$method]*45000){throw 'An original 45-second branch or retirement cut was lost.'}
            }
            $other=@($names|Where-Object {$_ -cnotin @($methods.Keys|ForEach-Object {$prefix+$_})})
            $current=Get-OrdinaryUserNamespaceBudgetMilliseconds -TestCount $other.Count -TestNames $other -Scope S06
            $legacy=Get-OrdinaryUserNamespaceBudgetMilliseconds -TestCount $other.Count -TestNames $other
            if($current -ne $legacy -or $other -cnotcontains ($prefix+'NativeScopedRecoveryKeepsABusyRootClosedWhileAnotherRootAcceptsControlledWork')){throw 'A different lifecycle, root-isolation or recovery budget changed.'}
            if(@($catalog.required.deferredP079|Where-Object {$_ -cin $names -or $_ -cin @($catalog.required.native)}).Count){throw 'A deferred method entered a required S06 selection.'}
            $refused=$false
            try{Get-OrdinaryUserNamespaceBudgetMilliseconds -TestCount 109 -Scope S06|Out-Null}catch{$refused=$true}
            if(-not $refused){throw 'Count-only selection cannot establish S06 scope.'}
            """;
        string root = Path.Combine(Environment.GetEnvironmentVariable("MP_TEST_WORKSPACE") ?? Path.GetTempPath(), "MirrorPulse-p079-budget-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            string path = Path.Combine(root, "verify.ps1");
            await File.WriteAllTextAsync(path, script);
            var result = await RunAsync(path, "-Repository", repository);
            Assert.AreEqual(0, result.ExitCode, result.Output);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    [DataRow("native", false)]
    [DataRow("deferredP079", true)]
    public async Task DeferredAndRequiredNativeResultsCannotSubstituteForEachOther(string suite, bool addForeign)
    {
        string repository = TestRepository.FindRepositoryRoot();
        using var catalog = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(repository, "eng", "test-suites.json")));
        var required = catalog.RootElement.GetProperty("required");
        string[] names = required.GetProperty("deferredP079").EnumerateArray().Select(item => item.GetString()!).ToArray();
        if (addForeign) names = names.Append(required.GetProperty("native")[0].GetString()!).ToArray();
        string root = Path.Combine(Environment.GetEnvironmentVariable("MP_TEST_WORKSPACE") ?? Path.GetTempPath(), "MirrorPulse-p079-results-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            XNamespace ns = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";
            var definitions = new XElement(ns + "TestDefinitions");
            var results = new XElement(ns + "Results");
            foreach (string name in names)
            {
                string id = Guid.NewGuid().ToString("D");
                int separator = name.LastIndexOf('.');
                definitions.Add(new XElement(ns + "UnitTest", new XAttribute("id", id),
                    new XAttribute("storage", "MirrorPulse.CloudFiles.CfSharp.Tests.dll"),
                    new XElement(ns + "TestMethod", new XAttribute("className", name[..separator]), new XAttribute("name", name[(separator + 1)..]))));
                results.Add(new XElement(ns + "UnitTestResult", new XAttribute("testId", id), new XAttribute("outcome", "Passed")));
            }
            new XDocument(new XElement(ns + "TestRun", definitions, results)).Save(Path.Combine(root, "fixture.trx"));
            var result = await RunAsync(Path.Combine(repository, "eng", "verify-test-results.ps1"), "-Suite", suite, "-ResultsDirectory", root);
            Assert.AreNotEqual(0, result.ExitCode, result.Output);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static async Task<(int ExitCode, string Output)> RunAsync(string script, params string[] arguments)
    {
        var start = new ProcessStartInfo("pwsh") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in new[] { "-NoProfile", "-File", script }.Concat(arguments)) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        Task<string> output = process.StandardOutput.ReadToEndAsync(), error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await output + await error);
    }
}

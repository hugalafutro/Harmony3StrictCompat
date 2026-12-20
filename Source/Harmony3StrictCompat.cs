using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using System.Text.RegularExpressions;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;
using Verse.Profile;

namespace Harmony3StrictCompat
{
	// Local stop-gap fixes for RimWorld 1.7 (Harmony 3, Unity replaced by UnityStubs).
	// Every entry is temporary: remove it once the affected mod ships its own fix.
	public class Harmony3StrictCompatMod : Mod
	{
		public Harmony3StrictCompatMod(ModContentPack content) : base(content)
		{
			ArchivePreviousLogs();
			var harmony = new Harmony(content.PackageId);
			var ctor = AccessTools.Constructor(typeof(Patch), [typeof(HarmonyMethod), typeof(int), typeof(string)]);
			harmony.Patch(ctor, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(PatchCtorPrefix)));
			harmony.Patch(AccessTools.Method(typeof(PatchOperation), nameof(PatchOperation.Apply)),
				prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(FixXpathPrefix)));
			harmony.Patch(AccessTools.Method(typeof(PatchOperation), nameof(PatchOperation.Apply)),
				prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(SkipConditionalPrefix)));
			harmony.Patch(AccessTools.Method(typeof(PatchOperation), nameof(PatchOperation.Apply)),
				prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(ObsoleteOpPrefix)));
			harmony.Patch(AccessTools.Method(typeof(PatchProcessor), nameof(PatchProcessor.Patch)),
				prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(PatchDeclaredMethod)) { priority = Priority.First });
			var sbo = Target("SensibleBedOwnership.Patch_ReservationManager:Prefix");
			if (sbo != null)
				harmony.Patch(sbo, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(SboUnspawnedBedPrefix)));
			harmony.Patch(AccessTools.Method(typeof(Pawn_NeedsTracker), "ShouldHaveNeed"),
				prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(NoNeedsBeforeWorld)) { priority = Priority.First });
			harmony.Patch(AccessTools.Method(typeof(Game), nameof(Game.FinalizeInit)),
				postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(DropWorldCopiesOfShipPawns)));
			harmony.Patch(AccessTools.Method(typeof(Game), nameof(Game.FinalizeInit)),
				postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(RepairMissingLeaders)));
			if (Target("TD_Enhancement_Pack.Alert_Deterioration:get_DeterioratingThings") is { } tdDeteriorating)
			{
				Target("TD_Enhancement_Pack.Alert_Deterioration+<get_DeterioratingThings>d__1:MoveNext"); // fingerprint only: the iterator body filtered below
				harmony.Patch(tdDeteriorating, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(TdDeteriorationNoCorpses)));
			}
			var tdSkillArrow = Target("TD_Enhancement_Pack.SkillLearningIndicator:LabelLearning");
			var uirCardSkill = Target("UIRethemed.ColonistCard.Glance:DrawSkill");
			if (tdSkillArrow != null && uirCardSkill != null)
			{
				tdLearningArrow = (Action<SkillRecord, Rect, float>)tdSkillArrow.CreateDelegate(typeof(Action<SkillRecord, Rect, float>));
				uirCardSettings = AccessTools.Field(AccessTools.TypeByName("UIRethemed.ColonistCard.UIRethemedColonistCardMod"), "Settings");
				uirSkillLevelLeft = AccessTools.Field(AccessTools.TypeByName("UIRethemed.ColonistCard.UIRethemedColonistCardSettings"), "skillLevelLeft");
				harmony.Patch(uirCardSkill, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirCardSkillArrow)));
			}
			foreach (var levelUpHook in new[] { Target("LevelUp.Patcher:DirtyAptitudesPostfix"), Target("LevelUp.Patcher:LearnPostfix") })
				if (levelUpHook != null)
					harmony.Patch(levelUpHook, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(LevelUpOnlyPresentPawns)));
			if (Target("VanillaPsycastsExpanded.MeditationUtilities:CanUnlock") is { } vpeCanUnlock)
				harmony.Patch(vpeCanUnlock, transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(VpeDignifiedNeedsAnyTitle)),
					postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(VpeUsableFocusNoLockLine)));
			if (Target("VanillaPsycastsExpanded.Hediff_PsycastAbilities:ChangeLevel", args: [typeof(int), typeof(bool)]) is { } vpeChangeLevel)
				harmony.Patch(vpeChangeLevel, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(VpePsylinkLetterOnlyPresentPawns)));
			if (Target("TooManyMods.TMM_VPE_FirstPsylink_InitPatch:Postfix") is { } tmmFirstPsylink)
				harmony.Patch(tmmFirstPsylink, transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(TmmFirstPsylinkLetterOnlyPresentPawns)));
			if (Target("Genderbending_CorruptedObelisk.GenderedPawnDuplicatorUtility:TryAddBloodRelation") != null
				&& Target("RimWorld.AnomalyUtility:TryDuplicatePawn") is { } tryDuplicatePawn)
				harmony.Patch(tryDuplicatePawn, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(GcoNoDuplicateRelationForHostileClone)));
			if (Target("LegendaryBoss.EnemyHealthBarManager:ShouldShowBarFor") is { } legendaryBossShowBar)
				harmony.Patch(legendaryBossShowBar, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(LegendaryBossNoBarForCaptives)));
			if (Target("Verse.HediffComp_MessageBase:Message") is { } hediffMessage)
				harmony.Patch(hediffMessage, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(HediffMessageNeedsText)));
			if (Target("KanbanStockpileContinue.WorkGiver_RemoveExcessFromKanban:HasJobOnThing") is { } ksHasJob
				&& Target("KanbanStockpileContinue.WorkGiver_RemoveExcessFromKanban:JobOnThing") != null
				&& Target("KanbanStockpileContinue.KanbanStockpileAPI:InvokeExcessRemoved") is { } ksExcessEvent)
			{
				harmony.Patch(ksHasJob, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(KsRemoveExcessHasRealJob)));
				harmony.Patch(ksExcessEvent, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(KsNoEventWhileProbing)));
			}
			if (Target("VEF.Weapons.TeslaProjectile:Impact") is { } teslaImpact)
				harmony.Patch(teslaImpact, transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(TeslaFireVanillaRulesTranspiler)));
			if (AccessTools.TypeByName("PipeSystem.Building_Pipe") is { } pipeClass)
			{
				vefPipeClass = pipeClass;
				foreach (var monumentCheck in new[] { Target("RimWorld.PlaceWorker_MonumentMarker:AllowsPlacing"), Target("RimWorld.MonumentMarker:get_FirstDisallowedBuilding") })
					if (monumentCheck != null)
						harmony.Patch(monumentCheck, transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(MonumentPipesLikeConduitsTranspiler)));
			}
			var vqeaDeliver = Target("VanillaQuestsExpandedAncients.Building_PneumaticTubeLaunchPort:Deliver");
			if (vqeaDeliver != null)
				harmony.Patch(vqeaDeliver, transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(VqeaCapsuleContentsTranspiler)));
			var turretRadius = Target("RimWorld.PlaceWorker_ShowTurretRadius:AllowsPlacing");
			if (turretRadius != null)
				harmony.Patch(turretRadius, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(TurretRadiusAnyVerb)));
			if (AccessTools.TypeByName("AlphaBooks.StaticCollections") is { } abCollections
				&& AccessTools.TypeByName("AlphaBooks.AlphaBooks_JobDriver_Reading_ReadBook_Patch") == null
				&& Target("RimWorld.JobDriver_Reading:ReadBook") is { } readBook)
			{
				abRuinedBooks = AccessTools.Field(abCollections, "ruinedBooks");
				jobFinalizer = AccessTools.FieldRefAccess<JobDriver, Func<JobCondition, Job>>("finalizerJobFactory");
				harmony.Patch(readBook, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(AbRuinedBookCrumbles)));
			}
			if (AccessTools.TypeByName("AlphaBooks.StaticCollections") is { } abCollectionsFamily
				&& Target("LivingBonds.JobDriver_FamilyReading:MakeNewToils") is { } familyReading)
			{
				abRuinedBooks ??= AccessTools.Field(abCollectionsFamily, "ruinedBooks");
				// The stub only builds the iterator; the toils live in MoveNext, so fingerprint that too.
				Fingerprint("LivingBonds.JobDriver_FamilyReading:MakeNewToils/MoveNext", AccessTools.EnumeratorMoveNext(familyReading));
				harmony.Patch(familyReading, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(AbFamilyReadBookCrumbles)));
			}
			if (AccessTools.TypeByName("AlphaBooks.StaticCollections") is { } abCollectionsPolicy
				&& Target("AlphaBooks.AlphaBooks_Dialog_ManageReadingPolicies_PolicyGlobalFilter_Patch:ModifyPolicyFilter") != null
				&& Target("RimWorld.Dialog_ManageReadingPolicies:get_PolicyGlobalFilter") is { } policyGlobalFilter)
			{
				abRuinedBooks ??= AccessTools.Field(abCollectionsPolicy, "ruinedBooks");
				// Priority.Last: must run after Alpha Books' own postfix, which swaps in its filtered copy.
				harmony.Patch(policyGlobalFilter, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(AbRuinedBooksInReadingPolicy)) { priority = Priority.Last });
			}
			if (AccessTools.TypeByName("AlphaBooks.StaticCollections") is { } abCollectionsPick
				&& Target("AlphaBooks.ReadingOutcomeDoer_Text:DoesProvidesOutcome") != null
				&& Target("Verse.BookUtility:TryGetRandomBookToRead") is { } randomBook)
			{
				abRuinedBooks ??= AccessTools.Field(abCollectionsPick, "ruinedBooks");
				harmony.Patch(randomBook, transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(AbRuinedBooksInRandomPoolTranspiler)));
			}
			foreach (var readStart in new[] { Target("RimWorld.JobDriver_Reading:Notify_Starting"), Target("AlphaBooks.JobDriver_ReadAlphaBook:Notify_Starting") })
				if (readStart != null)
					harmony.Patch(readStart, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(OrderedReadUnforbidsBook)));
			if (Target("RimWorld.PawnRelationWorker_Sibling:CreateRelation") is { } siblingRelation)
				harmony.Patch(siblingRelation, finalizer: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(SiblingRelationGuard)));
			var normalCanGenerate = Target("RimWorld.PawnGroupKindWorker_Normal:CanGenerateFrom");
			if (normalCanGenerate != null)
				harmony.Patch(normalCanGenerate, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(NormalGroupYieldsPawns)));
			var srDuration = Target("SkilledRefueling.HarmonyPatches:GetRefuelDuration");
			var srSpeed = Target("SkilledRefueling.RefuelingUtility:RefuelingSpeedForPawn");
			if (srDuration != null && srSpeed != null)
			{
				srOwnerField = AccessTools.DeclaredField(srDuration.DeclaringType, "JD_RefuelField");
				if (srOwnerField == null)
					Log.Error("[Harmony3StrictCompat] SkilledRefueling.HarmonyPatches.JD_RefuelField no longer exists: its mod updated, remove or redo this fix");
				else
				{
					srRefuelSpeed = (Func<Pawn, float>)srSpeed.CreateDelegate(typeof(Func<Pawn, float>));
					harmony.Patch(srDuration, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(SrRefuelDuration)));
				}
			}
			var rpDismiss = Target("RimPacts.WorldComponent_RimPacts:DismissExilePawn");
			if (rpDismiss != null)
				harmony.Patch(rpDismiss, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(RpReplaceDismissedLeader)));
			var rpFail = Target("RimPacts.WorldComponent_RimPacts:ApplyProtectionFailure");
			rpIsProtected = Target("RimPacts.WorldComponent_RimPacts:IsProtectedByTradePact");
			if (rpFail != null && rpIsProtected != null)
				harmony.Patch(rpFail, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(RpProtectionOnlyRoutes)));
			if (Target("RimPacts.WorldComponent_RimPacts:TryRevertConquered") is { } rpRevert
				&& Target("RimPacts.WorldComponent_RimPacts:OriginalOwnerOf") is { } rpOwner)
			{
				rpOriginalOwnerOf = rpOwner;
				rpAbsorbPlans = AccessTools.Field(rpRevert.DeclaringType, "absorbPlans");
				rpPlanLoser = AccessTools.Field(AccessTools.Inner(rpRevert.DeclaringType, "AbsorbPlan"), "loser");
				if (rpAbsorbPlans != null && rpPlanLoser != null)
					harmony.Patch(rpRevert, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(RpNoRevoltToAbsorbed)));
			}
			var rpTick = Target("RimPacts.WorldComponent_RimPacts:WorldComponentTick");
			rpDefAutoTick = Target("RimPacts.WorldComponent_RimPacts:DefAutoTick");
			Target("RimPacts.WorldComponent_RimPacts:DefAutoOne"); // fingerprint only: applies the pending wounds DefAutoTick reaches
			if (rpTick != null && rpDefAutoTick != null)
			{
				rpDefendMission = AccessTools.PropertyGetter(rpTick.DeclaringType, "DefendMission");
				rpDefAutoRecs = AccessTools.Field(rpTick.DeclaringType, "defAutoRecs");
				rpDefAutoSettled = AccessTools.Field(AccessTools.TypeByName("RimPacts.DefAutoRec"), "settled");
				if (rpDefendMission != null && rpDefAutoRecs != null && rpDefAutoSettled != null)
					harmony.Patch(rpTick, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(RpAutoDefenseFinishes)));
				else
					Log.Error("[Harmony3StrictCompat] RimPacts DefendMission/defAutoRecs changed: its mod updated, redo the auto-defense wounds fix");
			}
			if (Target("RimPacts.WorldComponent_RimPacts:WardLordPawns") is { } rpWard && Target("RimPacts.HediffComp_RptDropOnPlayerOwned:CompPostTick") is { } rpWardTick
				&& Harmony3StrictCompatMod.GetterByName("RimPacts.RimPactsMod:Settings") is { } rpSettingsGet && Harmony3StrictCompatMod.FieldByName("RimPacts.RimPactsSettings:wardTraderTemp") is { } rpWardOn)
			{
				rpSettingsGetter = rpSettingsGet;
				rpWardTraderTemp = rpWardOn;
				harmony.Patch(rpWard, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(RpWardOnlyWhenEnabled)));
				harmony.Patch(rpWardTick, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(RpWardDropWhenDisabled)));
			}
			if (Target("RimPacts.WorldComponent_RimPacts:CaravanGuardStep") is { } rpGuardStep
				&& Target("DressForTheWeather.PawnsArriveUtilities:DressPawnAppropriately") is { } dftwDress
				&& Target("DressForTheWeather.PawnsArriveUtilities:InitializeApparelPairs") is { } dftwPairs)
			{
				Target("DressForTheWeather.IncidentWorker_NeutralGroup_SpawnPawns:Postfix"); // fingerprint only: the hook these guards miss
				dftwDressCall = (Action<Pawn, Map>)dftwDress.CreateDelegate(typeof(Action<Pawn, Map>));
				dftwPairsCall = (Action)dftwPairs.CreateDelegate(typeof(Action));
				harmony.Patch(rpGuardStep, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(RpGuardStepBegin)),
					finalizer: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(RpGuardStepEnd)));
				harmony.Patch(AccessTools.Method(typeof(Lord), nameof(Lord.AddPawn)), postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(RpGuardDressForWeather)));
			}
			guiWrapBsb = AccessTools.TypeByName("BetterScrollBar.ScrollBarBackend");
			if (guiWrapBsb != null && AccessTools.TypeByName("RimWorldWaylith.Imgui.ImGuiHost") is { } imguiHost
				&& AccessTools.Inner(imguiHost, "Activation") is { } activation && AccessTools.DeclaredConstructor(activation, [imguiHost]) is { } activationCtor)
			{
				Fingerprint("RimWorldWaylith.Imgui.ImGuiHost+Activation:.ctor", activationCtor);
				harmony.Patch(activationCtor, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(GuiHostKeepModBackends)));
			}
			// Too Many Mods' Merchant Guild x Vehicle Framework patches fail on VF 1.7; Source/Vehicles replaces them.
			if (AccessTools.TypeByName("TooManyMods.Compat_MerchantGuild_TradeArrivalOption")?.TypeInitializer is { } tmmGuild)
			{
				Fingerprint("TooManyMods.Compat_MerchantGuild_TradeArrivalOption:.cctor", tmmGuild);
				harmony.Patch(tmmGuild, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(SkipOriginal)));
				tmmGuildSkipped = true;
			}
			if (Target("Rachek128.RitualAttenuation.RitualExtendedDataRef:get_Comp") is { } raComp)
			{
				raLord = AccessTools.FieldRefAccess<Lord>(raComp.DeclaringType, "lord");
				raCompIndex = AccessTools.FieldRefAccess<int>(raComp.DeclaringType, "compIndex");
				harmony.Patch(raComp, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(RaCompWithoutPrecept)));
			}
			var trWindow = AccessTools.TypeByName("TriumphantResearch.Window_ResearchComplete");
			var trCtor = trWindow == null ? null : AccessTools.DeclaredConstructor(trWindow, [typeof(ResearchProjectDef)]);
			if (trCtor != null)
			{
				Fingerprint("TriumphantResearch.Window_ResearchComplete:.ctor", trCtor);
				harmony.Patch(trCtor, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(TrFillEmptyCarousel)));
			}
			var mvcfStat = Target("MVCF.Utilities.VerbStatsUtility:GetStatValue");
			if (mvcfStat != null)
			{
				harmony.Patch(mvcfStat, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(MvcfUnsetVerbStat)));
				var mvcfRow = Target("MVCF.Utilities.VerbStatsUtility:CreateAverageStat",
					args: [typeof(List<VerbProperties>), typeof(StatDef), typeof(ThingDef), typeof(StatCategoryDef)]);
				if (mvcfRow != null)
					harmony.Patch(mvcfRow, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(MvcfHideUnsetStatRow)));
				var mvcfRows = Target("MVCF.Utilities.VerbStatsUtility:DisplayStatsForVerbs");
				if (mvcfRows != null)
				{
					// The stub only builds the iterator; the Range bug lives in MoveNext, so fingerprint that too.
					Fingerprint("MVCF.Utilities.VerbStatsUtility:DisplayStatsForVerbs/MoveNext", AccessTools.EnumeratorMoveNext(mvcfRows));
					harmony.Patch(mvcfRows, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(MvcfFixRange)));
				}
			}
			var guDismount = Target("GiddyUp.MountUtility:Dismount");
			if (guDismount != null)
				harmony.Patch(guDismount, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(GuKeepTravelFocus)),
					postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(GuRestoreTravelFocus)));
			var guMountable = Target("GiddyUp.IsMountableUtility:IsMountable");
			if (guMountable != null)
				harmony.Patch(guMountable, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(GuNoForbiddenMount)));
			var guRiderDismount = Target("GiddyUp.Jobs.JobDriver_Mounted:RiderShouldDismount");
			if (guRiderDismount != null)
				harmony.Patch(guRiderDismount, transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(GuRepathToThingTranspiler)));
			var wavesLimits = Target("RimWorldWaves.Swimming:Limits");
			if (wavesLimits != null)
				harmony.Patch(wavesLimits, transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(WavesDrownHediffTranspiler)));
			var vsieTeach = Target("VanillaSocialInteractionsExpanded.InteractionWorker_Teaching:Interacted");
			if (vsieTeach != null)
			{
				vsieSkillToTeach = AccessTools.Method(vsieTeach.DeclaringType, "GetSkillDefToTeach");
				vsieManager = AccessTools.PropertyGetter(AccessTools.TypeByName("VanillaSocialInteractionsExpanded.VSIE_Utils"), "SocialInteractionsManager");
				vsiePupils = AccessTools.Field(AccessTools.TypeByName("VanillaSocialInteractionsExpanded.SocialInteractionsManager"), "teachersWithPupils");
				vsieTopic = AccessTools.Constructor(AccessTools.TypeByName("VanillaSocialInteractionsExpanded.TeachingTopic"), [typeof(Pawn), typeof(SkillDef)]);
				if (vsieSkillToTeach != null && vsieManager != null && vsiePupils != null && vsieTopic != null)
					harmony.Patch(vsieTeach, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(VsieTeachNeedsTopic)));
				else
					Log.Error("[Harmony3StrictCompat] VSIE teaching topic members no longer exist: its mod updated, remove or redo this fix");
			}
			var denDoors = Target("PositiveConnectionsNmSpc.RoomRoleWorker_Den:CountDoors");
			if (denDoors != null)
				harmony.Patch(denDoors, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(DenCountDoorsNullSafe)));
			var gojiParrot = Target("GojisMiscGenes.InteractionWorker_Interacted_Patch:Postfix");
			if (gojiParrot != null)
				harmony.Patch(gojiParrot, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(GojiParrotNeedsTracker)));
			harmony.Patch(AccessTools.Method(typeof(TraderCaravanUtility), nameof(TraderCaravanUtility.GetTraderCaravanRole)),
				postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(TraderRoleByTraderKind)));
			var hospRegear = Target("Hospitality.Utilities.SpawnGroupUtility:GenerateNewGearFor");
			if (hospRegear != null)
				harmony.Patch(hospRegear, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(HospKeepWarcasketGear)));
			var hcSlots = Target("HospitalityCasino.JobGiver_PlaySlotMachines:TryGiveJob");
			if (hcSlots != null)
				harmony.Patch(hcSlots, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(HcSlotsOnlyCasinoVisitors)));
			hcSlotDriver = AccessTools.TypeByName("HospitalityCasino.JobDriver_PlaySlotMachine");
			// the slot machine's tick action: the caller whose JoyTickCheckEnd calls are answered below
			if (hcSlotDriver != null && Target("HospitalityCasino.JobDriver_PlaySlotMachine+<>c__DisplayClass1_0:<MakeNewToils>b__1") != null)
				harmony.Patch(AccessTools.Method(typeof(JoyUtility), nameof(JoyUtility.JoyTickCheckEnd)),
					prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(HcSlotsWithoutRecreationNeed)));
			var amSubMap = Target("AncientMarketAI_Libraray.JobGier_EnterSubMap:TryGiveJob");
			if (amSubMap != null)
				harmony.Patch(amSubMap, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(AmSubMapDutyFirst)));
			var hcInsert = Target("HospitalityCasino.VendingMachineJobHelper:InsertCoin");
			hcCompType = AccessTools.TypeByName("HospitalityCasino.CompVendingMachine");
			if (hcInsert != null && hcCompType != null)
			{
				hcInsertCoin = (Func<Pawn, Thing, bool>)hcInsert.CreateDelegate(typeof(Func<Pawn, Thing, bool>));
				harmony.Patch(AccessTools.Method(typeof(JoyUtility), nameof(JoyUtility.JoyTickCheckEnd)),
					prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(HcChargeOtherTables)));
			}
			var hcInspect = Target("HospitalityCasino.CompVendingMachine:CompInspectStringExtra");
			if (hcInspect != null && hcCompType != null)
			{
				hcPricing = AccessTools.FieldRefAccess<int>(hcCompType, "pricing");
				hcItemPrice = AccessTools.Method(hcCompType, "GetSingleItemPrice");
				harmony.Patch(hcInspect, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(HcPricingLine)));
			}
			if (Target("Hospitality.JoyGiver_BuyStuff:CanEat") is { } hospCanEat)
				harmony.Patch(hospCanEat, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(HospTitleFood)));
			if (Target("Hospitality.JoyGiver_BuyStuff:Qualifies") is { } hospQualifies)
				harmony.Patch(hospQualifies, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(HospTitleFoodQualifies)));
			if (AccessTools.TypeByName("NonUnoPinata.Settings") is { } nupSettings
				&& AccessTools.Field(nupSettings, "player_downed_drop_equipment") is { } nupPlayerField
				&& AccessTools.Field(nupSettings, "nonplayer_downed_drop_equipment") is { } nupNonplayerField
				&& Target("Verse.Pawn_HealthTracker:CheckForStateChange") is { } healthStateCheck)
			{
				nupPlayerDownedDropEquipment = nupPlayerField;
				nupNonplayerDownedDropEquipment = nupNonplayerField;
				harmony.Patch(healthStateCheck, transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(NupNoManipulationDropTranspiler)));
			}
			if (Target("OgRepairGear.WorkGiver_OgRepairGear:NonScanJob") != null
				&& AccessTools.Field(AccessTools.TypeByName("Og_RepairGear.OgRepairGearMod"), "settings") is { } rygSettingsField
				&& AccessTools.Field(AccessTools.TypeByName("Og_RepairGear.OgRepairGearSettings"), "repairBelow") is { } rygRepairBelowField
				&& Target("RimWorld.JobGiver_OptimizeApparel:TryGiveJob") is { } optimizeApparel)
			{
				rygSettings = rygSettingsField;
				rygRepairBelow = rygRepairBelowField;
				harmony.Patch(optimizeApparel, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(RygRepairBeforeSwap)));
			}
			var hospPocket = Target("Hospitality.Utilities.ItemUtility:PocketHeadgear");
			if (hospPocket != null)
				harmony.Patch(hospPocket, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(HospKeepCasketHelmet)));
			if (AccessTools.TypeByName("VFEPirates.Apparel_Warcasket") != null
				&& Target("QuickFast.Source.H_ApparelPatches:ShouldHideApparel") is { } datHide)
				harmony.Patch(datHide, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(DatShowCasketPieces)));
			if (Target("QuickFast.Source.H_ApparelPatches:ShouldHideApparel") is { } datHideHeld)
			{
				harmony.Patch(datHideHeld, transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(DatHideHeldPawns)));
				if (ModsConfig.OdysseyActive && Target("QuickFast.Source.H_ApparelPatches:PatherCheck") is { } datPather)
				{
					harmony.Patch(datHideHeld, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(DatShowAllInVacuum)));
					harmony.Patch(datPather, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(DatVacuumRefresh)));
				}
			}
			if (Target("VEF.Apparels.CompShieldField:Draw") is { } fieldDraw)
				harmony.Patch(fieldDraw, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(ShieldFieldSkipUnspawned)));
			// Target, not AccessTools: BillCountCache fingerprints SpawnSetup later and would read back the patched IL
			if (Target("Verse.Pawn:SpawnSetup") is { } pawnSpawnSetup)
				harmony.Patch(pawnSpawnSetup, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(RenderRecacheOnSpawnChange)));
			harmony.Patch(AccessTools.Method(typeof(Pawn), nameof(Pawn.DeSpawn)), postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(RenderRecacheOnSpawnChange)));
			if (AccessTools.TypeByName("VFEPirates.Apparel_Warcasket") != null && Target("Verse.PawnRenderNode:AppendRequests") is { } nodeAppend)
				harmony.Patch(nodeAppend, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(WarcasketHidesGeneNodes)));
			if (Target("VEF.Apparels.CompShieldBubble:CompAllowVerbCast") is { } bubbleVerb)
				harmony.Patch(bubbleVerb, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(BubbleAllowsBeatFire)));
			if (Target("ZCB.BackstoryReplacementPatch:Postfix") is { } zcbAdult
				&& Target("AlteredCarbon.AC_Utils:IsEmptySleeve") is { } acIsEmptySleeve)
			{
				acEmptySleeve = AccessTools.MethodDelegate<Func<Pawn, bool>>(acIsEmptySleeve);
				harmony.Patch(zcbAdult, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(ZcbSkipSleeves)));
			}
			if (ModsConfig.IdeologyActive && Target("ZCB.ZCBackstoryDef:IsAcceptable") is { } zcbAcceptable)
				harmony.Patch(zcbAcceptable, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(ZcbNoPuristInTranshumanists)));
			var svPrefix = Target("SmarterVisitors.Trigger_TicksPassed_ActivateOn:Prefix");
			svStayTimer = AccessTools.TypeByName("Hospitality.Trigger_TicksPassedAndOkayToLeave");
			if (svPrefix != null && svStayTimer != null)
				harmony.Patch(svPrefix, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(SvOnlyStayTimer)),
					finalizer: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(SvAskDone)));
			var cfuLabel = Target("Caveworld_Flora_Unleashed.FruitingBody:get_LabelMouseover");
			if (cfuLabel != null)
				harmony.Patch(cfuLabel, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(CfuGrowthInLabel)));
			cfuFruit = AccessTools.TypeByName("Caveworld_Flora_Unleashed.FruitingBody");
			if (cfuFruit != null)
			{
				// Self-retiring: once the mod handles removal itself, a second decrement would be wrong.
				if (AccessTools.DeclaredMethod(cfuFruit, "DeSpawn") != null || AccessTools.DeclaredMethod(cfuFruit, "Destroy") != null)
					Log.Error("[Harmony3StrictCompat] Caveworld Flora FruitingBody now overrides DeSpawn/Destroy: its mod updated, colony regrow fix skipped, remove it");
				else
				{
					Target("Caveworld_Flora_Unleashed.GenCaveFungusReproduction:TryGrowMycelium");
					cfuMyceliumOf = AccessTools.FieldRefAccess<object>(cfuFruit, "Mycelium");
					var myc = AccessTools.TypeByName("Caveworld_Flora_Unleashed.Mycelium");
					cfuActualSize = AccessTools.FieldRefAccess<int>(myc, "actualSize");
					harmony.Patch(AccessTools.DeclaredMethod(typeof(Plant), nameof(Plant.DeSpawn)),
						prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(CfuFruitRemoved)));
					harmony.Patch(AccessTools.Method(typeof(Game), nameof(Game.FinalizeInit)),
						postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(CfuRecountColonies)));
				}
			}
			foreach (var msfSlider in new[] { "ModSettingsFramework.PatchOperationSliderFloat:ApplyWorker", "ModSettingsFramework.PatchOperationSliderInt:ApplyWorker" })
				if (Target(msfSlider) is { } msfApply)
					harmony.Patch(msfApply, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(MsfSliderAllNodes)));
			var lpInfo = Target("ilyvion.LoadingProgress.StartupImpact.ModInfoList:GetModInfoFor");
			if (lpInfo != null)
				harmony.Patch(lpInfo, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(LpLockEnter)),
					finalizer: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(LpLockExit)));
			if (AccessTools.TypeByName("NiceBillTab.BetterWorkbenchesIntegration") != null
				&& Target("ImprovedWorkbenches.Main:GetMaxBills") is { } bwmMaxBills)
			{
				Target("ImprovedWorkbenches.BillCopyPaste:CanWorkTableDoRecipeNow"); // fingerprint only: the one caller of GetMaxBills
				harmony.Patch(bwmMaxBills, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(BwmPasteLimitForNiceBillTab)));
			}
			if (Target("NiceBillTab.TabBillsDrawer:GetIconInternal") is { } nbtIcon)
				harmony.Patch(nbtIcon, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(NbtIconTintFromStuffOnly)));
			if (Target("NiceBillTab.TabBillsDrawer:IsAnyColonistWorkingOnBill") is { } nbtWorking)
				harmony.Patch(nbtWorking, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(NbtActiveBillAnyPlayerPawn)));
			var bwmFilters = Target("ImprovedWorkbenches.BillConfig_DoWindowContents_Patch:DrawFilters");
			if (bwmFilters != null)
				harmony.Patch(bwmFilters, transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(BwmClearStyleButton)));
			var bwmNav = Target("ImprovedWorkbenches.BillConfig_DoWindowContents_Patch:DrawWorkTableNavigation");
			if (bwmNav != null)
				harmony.Patch(bwmNav, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(BwmNavArrowsUp)));
			var lcBwm = Target("Inventory.BWM_DoWindowContentsPatch_Patch:Transpiler");
			lcCountAway = Target("Inventory.BWM_DoWindowContentsPatch_Patch:ShouldCountAway");
			if (lcBwm != null && lcCountAway != null && bwmFilters != null)
				harmony.Patch(lcBwm, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(LcBwmCountAway)));
			if (bwmFilters != null && lcCountAway != null)
				CountAwayNotForPerTag.Init(harmony, bwmFilters);
			// Vanilla bug, found through Modern Needs Tab; its prefix is fingerprinted so an MNT update gets re-checked.
			Target("ModernNeedsTab.Patch_Pawn_JobTracker_EndCurrentJob:Prefix");
			harmony.Patch(AccessTools.PropertyGetter(typeof(MinifiedThing), nameof(MinifiedThing.LabelNoCount)),
				prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(EmptyMinifiedLabel)));
			Target("RimWorld.Selector:SelectUnderMouse"); // fingerprint only: its lambda numbering can shift on a game update
			Target("VEF.Buildings.CompRandomBuildingGraphic:ChangeGraphic"); // fingerprint only, read here before other mods patch it (ReBuild: Doors and Corners prefixes it since 2026-12-18); patched in VefGraphicOnAdaptiveStorage
			if (Target("RimWorld.Selector+<>c:<SelectUnderMouse>b__45_0") is { } selectOrder)
				harmony.Patch(selectOrder, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(PlantGrowerSelectedFirst)));
			if (Target("Verse.GizmoGridDrawer:DrawGizmoGrid") is { } gizmoGrid)
				harmony.Patch(gizmoGrid, transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(GizmoHeightCoversShrunkRows)));
			// Vanilla: CompShuttle evicts quest escorts whose last despawn is years old; fingerprinted so a vanilla change gets re-checked.
			Target("RimWorld.CompShuttle:CompTick");
			RechargeBarInside.Init(harmony);
			ProgressBarMoteRespawn.Init(harmony);
			GeneExtractorSkipsDeathrest.Init(harmony);
			SmyhKeepActiveTexture.Init(harmony);
			GravshipLaunchKeptMapNoWarning.Init(harmony);
			FleetHoldLetsLeaversGo.Init(harmony);
			GravshipNonCrewLeave.Init(harmony);
			BasGravshipFlagForVge.Init(harmony);
			VqeArcComponentFindsComponent.Init(harmony);
			VqeArcCalibrationTimerReset.Init(harmony);
			VqeArcOverdriveCooldownLoad.Init(harmony);
			VqeGenetronGraphicsRefill.Init(harmony);
			VgeSynthesizerUnlinkWithoutNet.Init(harmony);
			GravshipTakesItsAreas.Init(harmony);
			GravshipLaunchDialogFitsText.Init(harmony);
			AirtightCheckCardinalOnly.Init(harmony);
			VgeVacBarrierColorGizmos.Init(harmony);
			GravEngineNoNestedSubstructureUpdate.Init(harmony);
			Vfem2ContractedRecipePaste.Init(harmony);
			ReplaceStuffSameDefInteractionSpot.Init(harmony);
			harmony.Patch(AccessTools.Method(typeof(CompTransporter), nameof(CompTransporter.Notify_ThingAdded)),
				postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(ShuttleClockStartsAtBoarding)));
			foreach (var csClean in new[] { "CommonSense.Utility+<>c__DisplayClass21_0:<CleanFilthToil>b__0", "CommonSense.Utility+<>c__DisplayClass21_0:<CleanFilthToil>b__1" })
				if (Target(csClean) is { } csToil)
					harmony.Patch(csToil, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(CsFilthGone)));
			if (Target("CommonSense.OpportunisticTasks:Cleaning_Opportunity") is { } csOpportunity)
				harmony.Patch(csOpportunity, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(CsNoSweepBeforeMedicalRest)));
			var prClean = Target("PrisonerRealism.JobGiver_CleanCell:ShouldClean");
			var carArea = Target("CleaningAreaRelaunched.CleaningAreaRelaunched_Util:GetCleanArea");
			if (prClean != null && carArea != null)
			{
				carCleanArea = (Func<Map, Area>)carArea.CreateDelegate(typeof(Func<Map, Area>));
				harmony.Patch(prClean, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(PrCleanOnlyInCleanArea)));
			}
			var hfmHunt = Target("aRandomKiwi.HFM.JobGiver_AnimalHunt:TryGiveJob");
			if (hfmHunt != null)
				harmony.Patch(hfmHunt, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(HfmPlayerAnimalsOnly)));
			var hdDelivering = Target("HaulersDream.StorageCommitments:IsDelivering");
			if (hdDelivering != null)
				harmony.Patch(hdDelivering, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(HdInventoryIsDelivering)));
			if (Target("HaulersDream.Alert_CannotUnloadInventory:Evaluate") is { } hdUnloadAlert)
				harmony.Patch(hdUnloadAlert, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(HdNoUnloadAlertWhileImmobile)));
			if (Target("HaulersDream.SharedInventoryApproach:MaybeApproach") is { } hdApproach)
				harmony.Patch(hdApproach, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(HdApproachEndsWithNeed)));
			if (AccessTools.TypeByName("UniqueMeleeWeapons.QuestPart_SpawnWarband") is { } umwWarband
				&& AccessTools.Field(umwWarband, "pawns") is { } umwPawns && umwPawns.FieldType == typeof(List<Pawn>))
			{
				umwWarbandPart = umwWarband;
				umwWarbandPawns = umwPawns;
				harmony.Patch(AccessTools.Method(typeof(Quest), nameof(Quest.CleanupQuestParts)),
					postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UmwDiscardWarband)));
				harmony.Patch(AccessTools.Method(typeof(Game), nameof(Game.FinalizeInit)),
					postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UmwDiscardEndedWarbands)));
			}
			// TEMPORARY probe (2026-11-18): what a job that restarts ten times a tick points at. Remove once the loops are solved.
			harmony.Patch(AccessTools.Method(typeof(Pawn_JobTracker), nameof(Pawn_JobTracker.StartJob)),
				prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(JobLoopProbeRemember)));
			harmony.Patch(AccessTools.Method(typeof(JobUtility), nameof(JobUtility.TryStartErrorRecoverJob)),
				prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(JobLoopProbe)));
			Target("HaulersDream.Patch_WorkGiver_DoBill_BatchRoute:Postfix"); // fingerprint only: the one route that can use another pawn's inventory stack
			var hdShare = Target("HaulersDream.InventoryShare:AddSharableStacksForBill");
			hdIsBatchBill = Target("HaulersDream.HaulersDreamGameComponent:IsBatchBill");
			hdCanPawnBatch = Target("HaulersDream.CraftBatchPlanner:CanPawnBatch");
			hdInstance = AccessTools.PropertyGetter(AccessTools.TypeByName("HaulersDream.HaulersDreamGameComponent"), "Instance");
			// Fingerprinted here, before this mod's own postfix below: the IL read back from a method that is
			// already patched differs on this runtime (VanillaWorkSearchScans relies on this method too).
			doBillJobOnThing = Target("RimWorld.WorkGiver_DoBill:JobOnThing");
			if (hdShare != null && hdIsBatchBill != null && hdCanPawnBatch != null && hdInstance != null && doBillJobOnThing != null)
			{
				harmony.Patch(hdShare, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(HdShareOnlyForBatchJobs)));
				harmony.Patch(doBillJobOnThing,
					postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(HdNoBillOnForeignInventory)) { priority = Priority.Last });
			}
			if (Target("RimWorld.WorkGiver_CookFillHopper:HopperFillFoodJob") is { } hopperFill)
				harmony.Patch(hopperFill, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(HopperFillCheapTestsFirst)),
					postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(HopperFillNeedsGoodCell)));
			if (Target("QualityBuilder._WorkGiver_ConstructFinishFrames:kickUnqualifiedBuilders") is { } qbKick)
				harmony.Patch(qbKick, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(QbKickScanCount)),
					transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(QbKickScanSpawnedOnly)));
			if (Target("RimWorld.TaleRecorder:RecordTale") is { } recordTale && Target("RimWorld.TaleData_Surroundings:GenerateFrom") is { } taleSurroundings)
			{
				harmony.Patch(recordTale, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(WoundedTaleBegin)),
					finalizer: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(WoundedTaleEnd)));
				harmony.Patch(taleSurroundings, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(WoundedTaleKeepRoomStats)),
					finalizer: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(WoundedTaleRoomDirtyAgain)));
			}
			if (Target("RimWorld.IncidentWorker_Raid:TryGenerateRaidInfo") is { } raidInfo)
				harmony.Patch(raidInfo, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(FriendlyRaidDressedForCold)));
			// Smarter Visitors' leave dialog gets Event Image Popup's visitor picture; both mods fingerprinted.
			var eipAdd = Target("EventImagePopup.Patch_WindowStackAdd:Prefix");
			if (Target("StylishDialogs.CollageLayout:Decoration") != null && Target("StylishDialogs.DialogCollagePatch:Place") != null
				&& Target("StylishDialogs.DialogCollagePatch:Get") is { } sdGet)
			{
				sdGetDialog = sdGet;
				sdPortrait = AccessTools.Property(AccessTools.TypeByName("StylishDialogs.CollageDialog"), "Portrait");
				sdArt = AccessTools.Property(AccessTools.TypeByName("StylishDialogs.CollagePortrait"), "Art");
				if (sdPortrait != null && sdArt != null)
					harmony.Patch(AccessTools.Method(typeof(Window), "SetInitialSizeAndPosition"),
						postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(SdCenterPanel)) { after = ["costel.stylishdialogs"] });
				else
					Log.Error("[Harmony3StrictCompat] Stylish Dialogs CollageDialog.Portrait / CollagePortrait.Art changed: dialog panel not centred");
			}
			if (Target("VFEPirates.JobDriver_DoWelding:CollectIngredientsToils") is { } weldCollect
				&& Target("Shelf.HarmonyPatches:JumpIfTargetInisdeBillGiver") is { } shelfHook)
			{
				Fingerprint("VFEPirates.JobDriver_DoWelding:CollectIngredientsToils/MoveNext", AccessTools.EnumeratorMoveNext(weldCollect));
				shelfPickupHook = (Action<JobDriver_DoBill, Toil, Toil, TargetIndex, TargetIndex>)shelfHook.CreateDelegate(
					typeof(Action<JobDriver_DoBill, Toil, Toil, TargetIndex, TargetIndex>));
				harmony.Patch(weldCollect, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(WeldShelfPickup)));
			}
			var svLeave = svPrefix; // fingerprinted above, before its own patch (a second look after patching hashes differently)
			if (eipAdd != null && svLeave != null)
			{
				Target("EventImagePopup.ImageResolver:ResolveForIncident");
				var eipScope = AccessTools.TypeByName("EventImagePopup.Patch_IncidentScope");
				eipFrames = AccessTools.Field(eipScope, "Frames")?.GetValue(null);
				eipFrameType = eipScope?.GetNestedType("Frame");
				if (eipFrames != null && eipFrameType != null && AccessTools.Field(eipFrameType, "def") != null)
					harmony.Patch(AccessTools.Method(typeof(WindowStack), nameof(WindowStack.Add)),
						prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(SvLeaveDialogWithImage)) { priority = Priority.First },
						finalizer: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(SvLeaveDialogDone)));
				else
					Log.Error("[Harmony3StrictCompat] EventImagePopup.Patch_IncidentScope changed: Smarter Visitors' leave dialog shows no picture");
			}
			VisitorQuestionLetter.Init(harmony);
			var hdInit = Target("HaulersDream.CompositableLoadoutsCompat:InitKeepApi");
			var hdWanted = Target("HaulersDream.CompositableLoadoutsCompat:LoadoutWantedUnits");
			hdItemDefs = AccessTools.PropertyGetter(AccessTools.TypeByName("Inventory.Item"), "Defs");
			if (hdInit != null && hdWanted != null && hdItemDefs != null)
			{
				harmony.Patch(hdInit, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(HdBridgeKeepApi)));
				harmony.Patch(hdWanted, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(HdWantedUnits)));
			}
			// UIR 2026-11-19 moved the hover card and Theme from Inspector Tabs into Core (every module's cards draw there)
			var hcLineHeight = Target("UIRethemed.Core.HoverCard:LineHeight");
			var hcDrawGroup = Target("UIRethemed.Core.HoverCard:DrawGroup");
			var hcStatLine = Target("UIRethemed.Core.Theme:StatLine");
			hcGroupBodyWidth = Target("UIRethemed.Core.HoverCard:GroupBodyWidth");
			var hcLineType = AccessTools.TypeByName("UIRethemed.Core.HoverCard+Line");
			var hcLabelMethod = AccessTools.Method("UIRethemed.Core.Theme:Label", [typeof(Rect), typeof(string), typeof(TextAnchor), typeof(Color), typeof(GameFont)]);
			var hcBrightGetter = AccessTools.PropertyGetter(AccessTools.TypeByName("UIRethemed.Core.Theme"), "TextBright");
			if (hcLineHeight != null && hcDrawGroup != null && hcStatLine != null && hcGroupBodyWidth != null && hcLineType != null && hcLabelMethod != null && hcBrightGetter != null)
			{
				hcThemeLabel = (Action<Rect, string, TextAnchor, Color, GameFont>)hcLabelMethod.CreateDelegate(typeof(Action<Rect, string, TextAnchor, Color, GameFont>));
				hcTextBright = (Func<Color>)hcBrightGetter.CreateDelegate(typeof(Func<Color>));
				if (Target("UIRethemed.Core.Theme:HoverGlow") is { } hcGlow)
					hcHoverGlow = (Func<Rect, float, Rect?, bool>)hcGlow.CreateDelegate(typeof(Func<Rect, float, Rect?, bool>));
				hcLabel = AccessTools.Field(hcLineType, "label");
				hcValue = AccessTools.Field(hcLineType, "value");
				hcIcon = AccessTools.Field(hcLineType, "icon");
				hcBar = AccessTools.Field(hcLineType, "bar");
				hcAccent = AccessTools.Field(hcLineType, "accent");
				harmony.Patch(hcLineHeight, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(HcLineHeight)));
				harmony.Patch(hcDrawGroup, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(HcGroupEnter)),
					finalizer: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(HcGroupExit)));
				harmony.Patch(hcStatLine, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(HcWrapStatLine)));
			}
			var hcAddText = Target("UIRethemed.Core.HoverCard:AddText");
			var hcCardType = AccessTools.TypeByName("UIRethemed.Core.HoverCard+Card");
			var hcGroupType = AccessTools.TypeByName("UIRethemed.Core.HoverCard+Group");
			hcCardGroups = hcCardType == null ? null : AccessTools.Field(hcCardType, "groups");
			hcGroupTitle = hcGroupType == null ? null : AccessTools.Field(hcGroupType, "title");
			hcGroupLines = hcGroupType == null ? null : AccessTools.Field(hcGroupType, "lines");
			hcLineCtor = hcLineType == null ? null : AccessTools.Constructor(hcLineType, [typeof(string), typeof(string)]);
			if (hcAddText != null && hcCardGroups != null && hcGroupTitle != null && hcGroupLines != null && hcLineCtor != null)
				harmony.Patch(hcAddText, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(HcSentenceGroupTitle)));
			var vsieCured = Target("VanillaSocialInteractionsExpanded.Thought_CuredMyFriend:get_LabelCap");
			var vsieTale = AccessTools.TypeByName("VanillaSocialInteractionsExpanded.Tale_TriplePawn");
			var vsieNoticed = Target("VanillaSocialInteractionsExpanded.VSIE_Utils:HaveNoticedTale");
			if (vsieCured != null && vsieTale != null && vsieNoticed != null)
			{
				vsieTaleType = vsieTale;
				vsieFirst = AccessTools.Field(vsieTale, "firstPawnData");
				vsieSecond = AccessTools.Field(vsieTale, "secondPawnData");
				vsieThird = AccessTools.Field(vsieTale, "thirdPawnData");
				vsieHaveNoticed = (Func<Pawn, Tale, bool>)vsieNoticed.CreateDelegate(typeof(Func<Pawn, Tale, bool>));
				harmony.Patch(vsieCured, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(VsieCuredMyFriendLabel)));
			}
			var uirVacuum = Target("UIRethemed.InspectorTabs.GearTab:RefreshVacuumGauge");
			var uirGearTab = AccessTools.TypeByName("UIRethemed.InspectorTabs.GearTab");
			uirVacuumGauge = uirGearTab == null ? null : AccessTools.Field(uirGearTab, "vacuumGauge");
			uirVacuumLabelWidth = uirGearTab == null ? null : AccessTools.Field(uirGearTab, "vacuumLabelWidth");
			uirGaugeLabel = uirVacuumGauge == null ? null : AccessTools.Field(uirVacuumGauge.FieldType, "label");
			if (uirVacuum != null)
				harmony.Patch(uirVacuum, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirVacuumFontEnter)),
					finalizer: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirVacuumFontExit)));
			var uirSlotFor = Target("UIRethemed.InspectorTabs.GearTab:VanillaSlotFor");
			uirDollSlot = uirGearTab == null ? null : AccessTools.Inner(uirGearTab, "DollSlot");
			if (uirSlotFor != null && uirDollSlot != null && ModsConfig.IsActive("stevezero.FullArmorHandsFeet"))
				harmony.Patch(uirSlotFor, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirHandsFeetSlot)));
			var uirStatsPanel = Target("UIRethemed.InspectorTabs.GearTab:DrawStatsPanel");
			if (uirStatsPanel != null)
				harmony.Patch(uirStatsPanel, transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirStatsPanelOrder)));
			foreach (var m in new[] { "Contents", "Row" })
				if (Target("UIRethemed.InspectorTabs.GearCompareWindow:" + m) is { } uirCompare)
					harmony.Patch(uirCompare, transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirCompareSideColors)));
			var uirSlotLabel = Target("UIRethemed.InspectorTabs.GearTab:SlotLabel");
			if (uirSlotLabel != null)
				harmony.Patch(uirSlotLabel, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirShortSlotLabel)));
			var uirThingCard = Target("UIRethemed.InspectorTabs.GearTab:BuildThingCard");
			var uirCardType = AccessTools.TypeByName("UIRethemed.Core.HoverCard+Card");
			uirCardSubtitle = uirCardType == null ? null : AccessTools.Field(uirCardType, "subtitle");
			uirCardSubtitleColor = uirCardType == null ? null : AccessTools.Field(uirCardType, "subtitleColor");
			if (uirThingCard != null && uirCardSubtitle != null && uirCardSubtitleColor != null)
				harmony.Patch(uirThingCard, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirCardQualityOnlyColored)));
			else if (uirThingCard != null)
				Log.Error("[Harmony3StrictCompat] UIR Inspector Tabs HoverCard.Card subtitle fields changed: its mod updated, redo the quality-only colour tweak");
			if (AccessTools.TypeByName("VREArchon.RaidStrategyWorker_ArchonRaid") is { } archonStrategy)
			{
				if (AccessTools.DeclaredMethod(archonStrategy, "CanUseWith") != null)
					Log.Error("[Harmony3StrictCompat] VRE Archon's RaidStrategyWorker_ArchonRaid now has its own CanUseWith: its mod updated, check whether the Archon raid strategy fix is still needed");
				else if (Target("RimWorld.RaidStrategyWorker:CanUseWith") is { } raidStrategyCanUse)
					harmony.Patch(raidStrategyCanUse, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(ArchonStrategyArchonsOnly)));
			}
			if (Target("VREArchon.PawnsArrivalModeWorker_ArchonRaidArrival:Arrive") is { } archonArrive)
				harmony.Patch(archonArrive, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(ArchonRaidArrivalRightPawns)));
			if (Target("RimWorld.RestUtility:FindBedFor", args: [typeof(Pawn), typeof(Pawn), typeof(bool), typeof(bool), typeof(GuestStatus?)]) is { } findBed
				&& Target("RimWorld.RestUtility+<>c__DisplayClass14_1:<FindBedFor>b__0") is { } medBedValidator)
			{
				harmony.Patch(findBed, transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(MedBedSearchHeld)));
				harmony.Patch(medBedValidator, transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(MedBedSearchHeld)));
			}
			if (Target("VanillaLootBeams.MapComponent_VLB:MapComponentUpdate") is { } vlbUpdate)
				harmony.Patch(vlbUpdate, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(VlbCurrentMapOnly)));
			var smStockUpFilter = Target("SmartMedicine.Dialog_StockUp:<DoWindowContents>b__10_0");
			if (smStockUpFilter != null)
				harmony.Patch(smStockUpFilter, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(SmStockUpExtras)));
			var smStockingUp = Target("SmartMedicine.StockUpUtility:StockingUpOn", args: [typeof(Pawn), typeof(Thing)]);
			var dropUnused = Target("RimWorld.JobGiver_DropUnusedInventory:Drop");
			if (smStockingUp != null && dropUnused != null)
			{
				smIsStocked = (Func<Pawn, Thing, bool>)smStockingUp.CreateDelegate(typeof(Func<Pawn, Thing, bool>));
				harmony.Patch(dropUnused, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(SmKeepStockedItem)));
			}
			if (Target("SmartMedicine.JobGiver_StockUp+<>c__DisplayClass0_0:<Skip>b__1") is { } smSkipSurgery)
				harmony.Patch(smSkipSurgery, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(SmStockUpDespiteStalledSurgery)));
			if (Target("SmartMedicine.FindBestMedicine:Find") is { } smFind)
			{
				var evaluator = AccessTools.Inner(smFind.DeclaringType, "MedicineEvaluator");
				smEvalDistance = evaluator == null ? null : AccessTools.Field(evaluator, "distance");
				smEvalThing = evaluator == null ? null : AccessTools.Field(evaluator, "thing");
				smNearbySetting = AccessTools.Field(AccessTools.TypeByName("SmartMedicine.Settings"), "distanceToUseEqualOnGround");
				if (smEvalDistance != null && smEvalThing != null && smNearbySetting != null)
					harmony.Patch(smFind, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(SmFindRemember)),
						transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(SmNearbyInTiles)));
				else
					Log.Error("[Harmony3StrictCompat] Smart Medicine MedicineEvaluator/Settings fields changed: its mod updated, redo the nearby-medicine fix");
			}
			var uirqOf = Target("UIRethemed.Quests.RewardTiles:Of");
			uirqTile = AccessTools.TypeByName("UIRethemed.Quests.Tile");
			if (uirqOf != null && uirqTile != null)
				harmony.Patch(uirqOf, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirqRewardTiles)));
			var qcMod = AccessTools.TypeByName("QualityColorsMod"); // global namespace; only its settings class is in QualityColors
			qcSettings = qcMod == null ? null : AccessTools.Field(qcMod, "Settings");
			qcColors = qcSettings == null ? null : AccessTools.Field(qcSettings.FieldType, "Colors");
			if (qcColors != null)
			{
				// UIR Quests draws tile labels and tips through UI Rethemed - Core since its 2026-11-22 update.
				var uirqLabel = Target("UIRethemed.Core.Theme:LabelTruncated");
				var uirqRegion = Target("UIRethemed.Core.HoverCard:Region", args: [typeof(Rect), typeof(string), typeof(string), typeof(string), typeof(Color?)]);
				var uirqRegister = Target("UIRethemed.Core.HoverCard:Register", args: [typeof(Rect), typeof(string), typeof(string),
					AccessTools.TypeByName("UIRethemed.Core.ICardContent"), typeof(string), typeof(Color?), typeof(string), typeof(int)]);
				var uirqThemeLabelMethod = AccessTools.Method("UIRethemed.Core.Theme:Label", [typeof(Rect), typeof(string), typeof(TextAnchor), typeof(Color), typeof(GameFont)]);
				if (uirqLabel != null && uirqRegion != null && uirqRegister != null && uirqThemeLabelMethod != null)
				{
					uirqThemeLabel = (Action<Rect, string, TextAnchor, Color, GameFont>)uirqThemeLabelMethod.CreateDelegate(typeof(Action<Rect, string, TextAnchor, Color, GameFont>));
					harmony.Patch(uirqLabel, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirqLabelQuality)));
					harmony.Patch(uirqRegion, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirqTipTitle)),
						postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirqTipDone)));
					harmony.Patch(uirqRegister, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirqTipRegister)));
				}
			}
			var hdKeepCount = Target("HaulersDream.InventorySurplus:KeepCountOf");
			var smStockCount = Target("SmartMedicine.StockUpUtility:StockUpCount", args: [typeof(Pawn), typeof(ThingDef)]);
			if (hdKeepCount != null && smStockCount != null)
			{
				smStockCountOf = (Func<Pawn, ThingDef, int>)smStockCount.CreateDelegate(typeof(Func<Pawn, ThingDef, int>));
				harmony.Patch(hdKeepCount, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(HdKeepStockUpCount)));
			}
			var canHaul = Target("Verse.AI.HaulAIUtility:PawnCanAutomaticallyHaul");
			if (canHaul != null && ModsConfig.IsActive("orion.hospitality"))
				harmony.Patch(canHaul, transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(HaulAreaLabelNullSafe)));
			var unburnedWait = Target("Unburned.Pretty_Patch:Prefix");
			var vefVanillaMelee = Target("VEF.Weapons.MeleeReachCombatUtility:IsVanillaMeleeAttack");
			if (unburnedWait != null && vefVanillaMelee != null)
			{
				vefIsVanillaMelee = (Func<Verb, bool>)vefVanillaMelee.CreateDelegate(typeof(Func<Verb, bool>));
				harmony.Patch(unburnedWait, transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UnburnedKeepReachAutoAttack)));
			}
			var dsStructure = Target("Merthsoft.DesignatorShapes.Shapes.FloodFill:IsStructure");
			if (dsStructure != null)
				harmony.Patch(dsStructure, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(DsDoorIsStructure)));
			var flAnchored = Target("Flourish.Everyday.JobAnimationWorker_Anchored:Evaluate");
			var flDefType = AccessTools.TypeByName("Flourish.Everyday.JobAnimationDef");
			flAnchor = flDefType == null ? null : AccessTools.Field(flDefType, "anchor");
			flAnchorFacing = flDefType == null ? null : AccessTools.Field(flDefType, "anchorFacing");
			if (flAnchored != null && flAnchor != null && flAnchorFacing != null)
				harmony.Patch(flAnchored, transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(FlMirrorAnchorTranspiler)));
			var flDataFor = Target("YayoAnimation.HarmonyPatches.PawnPatches.ParallelGetPreRenderResultsPatch:DataFor");
			var flDataType = AccessTools.TypeByName("YayoAnimation.Data.PawnDrawData");
			flPddDef = flDataType == null ? null : AccessTools.Field(flDataType, "def");
			flPddTimelineStart = flDataType == null ? null : AccessTools.Field(flDataType, "timelineStart");
			flDefWorkerClass = flDefType == null ? null : AccessTools.Field(flDefType, "workerClass");
			flAnchoredWorker = flAnchored?.DeclaringType;
			if (flDataFor != null && flPddDef != null && flPddTimelineStart != null && flDefWorkerClass != null && flAnchoredWorker != null)
			{
				flDataForCall = (Func<Pawn, object>)flDataFor.CreateDelegate(typeof(Func<Pawn, object>));
				harmony.Patch(AccessTools.Method(typeof(PawnRenderUtility), nameof(PawnRenderUtility.DrawEquipmentAndApparelExtras)),
					postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(FlDrawAnchorTargetOverPawn)));
			}
			var vfetButton = Target("VFETribals.FactionUIUtility_DoWindowContents_Patch:Postfix");
			var uirThemed = Target("UIRethemed.Factions.FactionsTab:Themed");
			var uirButton = Target("UIRethemed.Core.CoreWidgets:Button");
			var uirIcon = Target("UIRethemed.Core.CoreWidgets:Icon");
			var uirBlue = AccessTools.PropertyGetter(AccessTools.TypeByName("UIRethemed.Core.Theme"), "HighlightBlue");
			vfetWindow = AccessTools.TypeByName("VFETribals.Window_CustomizeCornerstones");
			if (vfetButton != null && uirThemed != null && uirButton != null && uirIcon != null && uirBlue != null && vfetWindow != null)
			{
				uirFactionsThemed = (Func<Window, bool>)uirThemed.CreateDelegate(typeof(Func<Window, bool>));
				uirThemedButton = (Func<Rect, string, Texture, Color?, bool, string, GameFont, string, bool, bool, bool>)uirButton.CreateDelegate(
					typeof(Func<Rect, string, Texture, Color?, bool, string, GameFont, string, bool, bool, bool>));
				uirIconFor = (Func<string, Texture2D>)uirIcon.CreateDelegate(typeof(Func<string, Texture2D>));
				uirBlueColor = (Func<Color>)uirBlue.CreateDelegate(typeof(Func<Color>));
				harmony.Patch(vfetButton, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(VfetThemedCornerstones)));
				if (Target("UIRethemed.Core.CoreWidgets:ButtonWidth") is { } uirWidth)
					uirButtonWidth = (Func<string, bool, GameFont, float>)uirWidth.CreateDelegate(typeof(Func<string, bool, GameFont, float>));
				Target("UIRethemed.Factions.ModCompat:get_HeaderButtonsWidth");
				uirHeaderWidthCache = AccessTools.Field(AccessTools.TypeByName("UIRethemed.Factions.ModCompat"), "headerButtonsWidth");
				uirSpaceDefType = AccessTools.TypeByName("UIRethemed.Factions.TitleBarSpaceDef");
				uirSpaceWidth = uirSpaceDefType == null ? null : AccessTools.Field(uirSpaceDefType, "width");
			}
			var uirFace = Target("UIRethemed.MainBar.MenuWindow:Face");
			if (uirIconFor == null && AccessTools.Method("UIRethemed.Core.CoreWidgets:Icon") is { } iconFor)
				uirIconFor = (Func<string, Texture2D>)iconFor.CreateDelegate(typeof(Func<string, Texture2D>));
			if (uirFace != null && uirIconFor != null)
				harmony.Patch(uirFace, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirMenuModButtonIcon)));
			var uirReadoutFace = Target("UIRethemed.MainBar.BarControls:ReadoutFace");
			uirReadoutCard = uirReadoutFace == null ? null : AccessTools.Field(uirReadoutFace.GetParameters()[1].ParameterType, "card");
			if (uirReadoutCard != null)
			{
				uirTemperatureCard = Enum.Parse(uirReadoutCard.FieldType, "Temperature");
				harmony.Patch(uirReadoutFace, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirTemperatureOverlayClick)));
			}
			var uirClick = Target("UIRethemed.MainBar.BarControls:Click");
			var uirSetSpeed = Target("UIRethemed.MainBar.BarControls:SetSpeed");
			tdSettings = Harmony3StrictCompatMod.FieldByName("TD_Enhancement_Pack.Mod:settings");
			tdStopSlowdown = tdSettings == null ? null : AccessTools.Field(tdSettings.FieldType, "stopForcedSlowdown");
			if (uirClick != null && uirSetSpeed != null && tdStopSlowdown != null)
			{
				harmony.Patch(uirClick, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirSpeedTileShiftClick)));
				harmony.Patch(uirSetSpeed, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirSpeedFlyoutShiftClick)));
			}
			if (Target("AdaptiveMealBill.AdaptiveRecipeSelection:RecoverRecipe") is { } ambRecover)
			{
				var ambDef = AccessTools.TypeByName("AdaptiveMealBill.AdaptiveRecipeDef");
				ambMixed = AccessTools.Field(ambDef, "mixedRecipe");
				ambMeat = AccessTools.Field(ambDef, "meatRecipe");
				ambVeg = AccessTools.Field(ambDef, "vegRecipe");
				if (ambMixed != null && ambMeat != null && ambVeg != null)
					harmony.Patch(ambRecover, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(AmbRecoverByKind)));
			}
			var uirCareFor = Target("UIRethemed.InspectorTabs.CareSwitchDef:For");
			aegEnabled = Harmony3StrictCompatMod.FieldByName("AutoExtractGenes.AutoExtractGenesComp:isEnabled");
			if (uirCareFor != null && aegEnabled != null && Target("AutoExtractGenes.Utils:GetAutoExtractGenesComponent") is { } aegGet)
			{
				aegComp = (Func<Pawn, ThingComp>)aegGet.CreateDelegate(typeof(Func<Pawn, ThingComp>));
				harmony.Patch(uirCareFor, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(AegCareSwitchFor)));
			}
			if (Target("VFEF.CompScaresAnimals:ScareAnimals") is { } vfefScare)
				harmony.Patch(vfefScare, transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(ScarecrowSpawnedOnly)));
			if (Target("VanillaFurnitureExpandedFactory.Building_Conveyor:TryDumpItem") is { } vfeConveyorDump
				&& Target("VanillaFurnitureExpandedFactory.Building_Conveyor:SelectNextOutput") is { } vfeSelectNext)
			{
				var conveyor = vfeConveyorDump.DeclaringType;
				vffIsSplitter = AccessTools.FieldRefAccess<bool>(conveyor, "cachedIsSplitter");
				vffSelectedOutput = AccessTools.FieldRefAccess<Rot4>(conveyor, "cachedSelectedOutput");
				vffState = AccessTools.Field(conveyor, "state");
				vffMoving = Enum.ToObject(vffState.FieldType, 1); // ConveyorState.Moving
				vffSelectNext = vfeSelectNext;
				harmony.Patch(vfeConveyorDump, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(SplitterNoFrontDump)));
			}
			if (Target("VanillaFurnitureExpandedFactory.Building_Conveyor:CanTransferToStorage") is { } vfeCanStore
				&& Target("VanillaFurnitureExpandedFactory.Building_Conveyor:GetDumpCapability") is { } vfeDumpCapability
				&& Target("VanillaFurnitureExpandedFactory.Building_Conveyor:CompleteTransfer") is { } vfeCompleteTransfer
				&& Target("KanbanStockpileContinue.KanbanStockpileAPI:TryGetSettings") is { } ksGetSettings)
			{
				vffKanbanGet = (HdKanbanStackCap.KanbanGet)ksGetSettings.CreateDelegate(typeof(HdKanbanStackCap.KanbanGet));
				vffConveyor = vfeCanStore.DeclaringType;
				vffUnderground = AccessTools.TypeByName("VanillaFurnitureExpandedFactory.Building_UndergroundConveyorBase");
				vffEntrance = AccessTools.TypeByName("VanillaFurnitureExpandedFactory.Building_UndergroundConveyorEntrance");
				if (vffEntrance == null || vffUnderground == null || AccessTools.Field(vffUnderground, "linkedBuilding") == null)
					Log.Error("[Harmony3StrictCompat] VFE Factory underground conveyor types or linkedBuilding no longer exist: its mod updated, Kanban max stack fix not applied");
				else
				{
					vffLinked = AccessTools.FieldRefAccess<Thing>(vffUnderground, "linkedBuilding");
					var vfeBeltMerges = new[] { "TryAdd", "CanAcceptItem", "TransferItemTo", "CanTransferToTarget", "CanStackWithAny" }
						.Select(name => Target("VanillaFurnitureExpandedFactory.Building_Conveyor:" + name)).Where(method => method != null);
					foreach (var method in new[] { vfeCanStore, vfeDumpCapability, vfeCompleteTransfer }.Concat(vfeBeltMerges))
						harmony.Patch(method, transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(ConveyorKanbanCap)));
					if (vffCapReads != 11 || vffCapPlaces != 2)
						Log.Error($"[Harmony3StrictCompat] VFE Factory conveyor shape changed ({vffCapReads} stack limit reads, {vffCapPlaces} placements; expected 11 and 2): check the Kanban max stack fix");
				}
			}
			if (Target("EPrimeReadouts.GameCounts:AccumulateMap") is { } eprAccumulate
				&& Target("EPrimeReadouts.Core.CountAccumulator:AddSearch") is { } eprAdd
				&& AccessTools.TypeByName("VanillaFurnitureExpandedFactory.Building_Conveyor") is { } eprBelt)
			{
				eprAddSearch = eprAdd;
				eprBeltType = eprBelt;
				harmony.Patch(eprAccumulate, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(EprCountBeltStock)));
			}
			// Personal tweak: no grey group frame behind colonist-bar groups. Vanilla draws one per group as soon as a
			// second group exists (e.g. a caravan leaves). Only the drawing is skipped; frame clicks stay.
			if (Target("RimWorld.ColonistBarColonistDrawer:DrawGroupFrame") is { } groupFrame)
				harmony.Patch(groupFrame, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(SkipOriginal)));
			if (Target("Impact.ArmorDeflection:Prefix") is { } impactArmor)
				harmony.Patch(impactArmor, transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(ImpactBreachNaturalArmor)));
			if (Target("ColonyManagerRedux.Manager:FinalizeInit") is { } cmrInit)
				harmony.Patch(cmrInit, transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(CmrStartResearchOnce)));
			mfProps = AccessTools.TypeByName("MuzzleFlash.MuzzleFlashProps");
			if (mfProps != null && Target("Flourish.AnimEventWorkers:HasMuzzle") is { } flHasMuzzle)
				harmony.Patch(flHasMuzzle, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(FlSkipMuzzleFlashGuns)));
			if (AccessTools.TypeByName("Leo.Events.MineEntrance") != null && AccessTools.TypeByName("BiomesCore.DefModExtensions.BiomesMap") != null)
				harmony.Patch(AccessTools.Method(typeof(PocketMapUtility), nameof(PocketMapUtility.GeneratePocketMap)),
					prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(LeoSeamsRandomCavern)),
					postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(LeoSeamsRoofLava)));
			if (Target("ReplaceLib.Utils:RecipeUsersAreSame") is { } rlUsersSame)
				harmony.Patch(rlUsersSame, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(RlSameBenchesOnly)));
			Target("ReplaceLib.Utils:ProcessRecipes"); // fingerprint only: removes whatever RecipeUsersAreSame calls a duplicate
			if (PipeTapsAndDrains.Init())
			{
				harmony.Patch(AccessTools.Method(typeof(StoreUtility), nameof(StoreUtility.IsGoodStoreCell)),
					postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(PipeTapDrainCell)));
				harmony.Patch(AccessTools.Method(typeof(StoreUtility), nameof(StoreUtility.IsValidStorageFor), [typeof(IntVec3), typeof(Map), typeof(Thing)]),
					postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(PipeTapDrainValidCell)));
				harmony.Patch(AccessTools.Method(typeof(GridsUtility), nameof(GridsUtility.GetItemStackSpaceLeftFor)),
					postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(PipeDrainSpaceLeft)));
				harmony.Patch(AccessTools.Method(typeof(StorageSettings), nameof(StorageSettings.AllowedToAccept), [typeof(Thing)]),
					postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(PipeTapOverMaxUnstored)));
			}
			foreach (var alert in new[] { typeof(Alert_NeedResearchProject), typeof(Alert_NeedAnomalyProject) })
				harmony.Patch(AccessTools.Method(alert, "OnClick"), prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(ResearchAlertOpenTab)));
			if (Target("SmartDeconstruct.SmartDeconstructMod:getDesignation") is { } sdGetDesignation)
				harmony.Patch(sdGetDesignation, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(SdVeinDesignation)));
			harmony.Patch(AccessTools.Method(typeof(WildAnimalSpawner), "CommonalityOfAnimalNow"),
				prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(PocketMapAnimalCommonality)));
			harmony.Patch(AccessTools.Method(typeof(Precept_Ritual), nameof(Precept_Ritual.ExposeData)),
				prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(RitualSaveCompletedOnce)));
			var uirRowDraw = Target("UIRethemed.Notifications.StatusRow:Draw");
			var uirRowWidth = Target("UIRethemed.Notifications.StatusRow:WidthFor");
			var uirResolve = Target("UIRethemed.Notifications.NotificationStyles:Resolve");
			var uirColumnX = Target("UIRethemed.Notifications.Placement:ColumnX");
			var uirPosition = Target("UIRethemed.Notifications.Placement:get_Position");
			var uirHover = Target("UIRethemed.Core.ThemeMotion:Hover");
			Target("UIRethemed.Notifications.Patch_Messages_MessagesDoGUI:Transpiler");
			if (uirPosition != null)
			{
				uirPositionCall = uirPosition;
				uirTopRight = (int)Enum.Parse(uirPosition.ReturnType, "TopRight");
				uirMinimapType = AccessTools.TypeByName("SatelliteMinimap.MinimapWindow");
				uirTileFeatures = AccessTools.TypeByName("AlphaBiomes.AlphaBiomes_WorldInterface_CheckOpenOrCloseInspectPane_Patch") != null;
				if ((uirMinimapType != null || uirTileFeatures) && Target("UIRethemed.Notifications.Placement:TopStart") is { } uirTopStart)
					harmony.Patch(uirTopStart, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirTopRightUnderWindows)));
			}
			if (Target("SatelliteMinimap.Feed:GatherCore") is { } smGather && Target("SatelliteMinimap.Feed:Add") is { } smAdd
				&& Target("SatelliteMinimap.MinimapWindow:OpenLayersMenu") is { } smMenu && Target("SatelliteMinimap.MinimapWindow:Toggle") is { } smToggle
				&& Target("SatelliteMinimap.MinimapSettings:ExposeData") is { } smExpose)
			{
				smToggleCall = smToggle;
				smCountsField = AccessTools.Field(smGather.DeclaringType, "Counts");
				smVehicleType = AccessTools.TypeByName("Vehicles.VehiclePawn");
				harmony.Patch(smGather, transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(SmGatherWithoutMechs)));
				harmony.Patch(smAdd, transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(SmRaiseMarkerCap)));
				harmony.Patch(smMenu, transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(SmLayersMenuWithMechs)));
				harmony.Patch(smExpose, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(SmExposeShowMechs)));
			}
			if (Target("UIRethemed.Notifications.FoodReadout:Read") is { } uirFoodRead && Target("UIRethemed.Notifications.FoodReadout:Draw") is { } uirFoodDraw
				&& AccessTools.Field(uirFoodRead.DeclaringType, "nextRead") is { IsStatic: true } uirFoodNext && AccessTools.Field(uirFoodRead.DeclaringType, "shows") is { IsStatic: true } uirFoodShows)
			{
				uirFoodNextRead = uirFoodNext;
				uirFoodShowsField = uirFoodShows;
				harmony.Patch(uirFoodDraw, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirFoodNoteHover)));
				harmony.Patch(uirFoodRead, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirFoodHoldWhileHovered)),
					postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirFoodReadEvery5s)));
			}
			if (Target("UIRethemed.ColonistCard.InfoList:Defer") is { } uirInfoDefer && Target("UIRethemed.ColonistCard.InfoList:DrawRow") is { } uirInfoDrawRow)
			{
				harmony.Patch(uirInfoDefer, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirInfoStripStackNote)));
				harmony.Patch(uirInfoDrawRow, transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirInfoRowHoverCard)));
			}
			if (uirRowDraw != null && uirRowWidth != null && uirResolve != null && uirColumnX != null && uirPosition != null && uirHover != null)
			{
				uirRowDrawCall = uirRowDraw;
				uirRowWidthCall = (Func<string, float>)uirRowWidth.CreateDelegate(typeof(Func<string, float>));
				uirColumnXCall = (Func<float, float>)uirColumnX.CreateDelegate(typeof(Func<float, float>));
				uirHoverCall = (Func<Rect, int, bool, float>)uirHover.CreateDelegate(typeof(Func<Rect, int, bool, float>));
				uirBottomRight = (int)Enum.Parse(uirPosition.ReturnType, "BottomRight");
				uirMiddleRight = (int)Enum.Parse(uirPosition.ReturnType, "MiddleRight");
				if (Target("UIRethemed.Core.HoverCard:Region", args: [typeof(Rect), typeof(string), typeof(string), typeof(string), typeof(Color?)]) is { } uirHoverCard)
					uirHoverRegion = (Action<Rect, string, string, string, Color?>)uirHoverCard.CreateDelegate(typeof(Action<Rect, string, string, string, Color?>));
				uirPlacedDraw = Target("UIRethemed.Core.HoverCard:DrawPlaced");
				var uirPlacedSize = Target("UIRethemed.Core.HoverCard:PlacedSize");
				var uirBeside = Target("UIRethemed.Notifications.Placement:BesideX");
				if (uirPlacedDraw != null && uirPlacedSize != null && uirBeside != null)
				{
					uirPlacedSizeCall = (Func<string, string, Vector2>)uirPlacedSize.CreateDelegate(typeof(Func<string, string, Vector2>));
					uirBesideCall = (Func<Rect, float, float, float>)uirBeside.CreateDelegate(typeof(Func<Rect, float, float, float>));
				}
				else uirPlacedDraw = null;
				uirResolveCall = uirResolve;
				UirMessagesSectionSetup(harmony);
				harmony.Patch(AccessTools.Method(typeof(Messages), nameof(Messages.MessagesDoGUI)),
					prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirMessagesInStack)));
				harmony.Patch(AccessTools.PropertyGetter(typeof(Message), "TimeLeft"),
					postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirLongerMessages)));
			}
			var acInject = Target("AutoCastSpecialistCommands.AutoCastToilInjector:Inject");
			Target("AutoCastSpecialistCommands.Patch_JobDriver_Mine_MakeNewToils:Postfix");
			acSettings = AccessTools.Field(AccessTools.TypeByName("AutoCastSpecialistCommands.AutoCastSpecialistCommands"), "settings");
			acMiningOn = AccessTools.Field(AccessTools.TypeByName("AutoCastSpecialistCommands.AutoCastSpecialistCommandsSettings"), "enableAutoCastMiningCommand");
			if (acInject != null && acSettings != null && acMiningOn != null)
			{
				acInjectCall = (AcInject)acInject.CreateDelegate(typeof(AcInject));
				foreach (var driver in new[] { typeof(JobDriver_Mine), typeof(JobDriver_ConstructFinishFrame) })
					harmony.Patch(AccessTools.DeclaredMethod(driver, "MakeNewToils"),
						postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(AcStonecallWhenWorking)));
				Target("AutoCastSpecialistCommands.Patch_Pawn_GetGizmos:GizmoOnGUIPrefix");
				Target("AutoCastSpecialistCommands.Patch_Pawn_GetGizmos:GizmoOnGUIPostfix");
				acAutoTex = AccessTools.Field(AccessTools.TypeByName("AutoCastSpecialistCommands.Patch_Pawn_GetGizmos"), "AutoCastTex");
				var gizmoGui = AccessTools.Method(typeof(Command), "GizmoOnGUIInt");
				harmony.Patch(gizmoGui, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(AcStonecallRightClick)),
					postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(AcStonecallAutoIcon)));
				harmony.Patch(AccessTools.Method(typeof(Command_Ability), nameof(Command_Ability.ProcessInput)),
					prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(AcStonecallNoRightClickCast)));
			}
			var umDialog = Target("UsefulMarks.Dialog_NamePawn_DoWindowContents_Patch:Postfix");
			if (umDialog != null)
			{
				umNames = AccessTools.Field(typeof(Dialog_NamePawn), "names");
				umTextboxName = AccessTools.Field(AccessTools.Inner(typeof(Dialog_NamePawn), "NameContext"), "textboxName");
				if (umNames != null && umTextboxName != null)
					harmony.Patch(umDialog, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UmMarksOnlyBesideTitleRow)));
			}
			var umInspect = Target("UsefulMarks.Patch_MainTabWindow_Inspect_DoInspectPaneButtons:Prefix");
			if (umInspect != null)
				harmony.Patch(umInspect, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UmInspectButtonsPawnOnly)));
			if (Target("AlteredCarbon.JobGiver_Reload_TryGiveJob_Patch:Postfix") is { } acReload)
				harmony.Patch(acReload, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(AcBeltReloadOnlyWithVefShield)));
			if (Target("AlteredCarbon.FloatMenuOptionProvider_ChargeCuirassierBelt:GetSingleOptionFor") is { } acChargeOption)
				harmony.Patch(acChargeOption, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(AcBeltReloadOnlyWithVefShield)));
			if (ModsConfig.IsActive("wowgag.RimPacts"))
				harmony.Patch(AccessTools.Method(typeof(LetterStack), nameof(LetterStack.ReceiveLetter), [typeof(Letter), typeof(string), typeof(int), typeof(bool)]),
					prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(RptTitleCaseLetter)));
			var uirccTheming = Target("UIRethemed.ColonistCard.Card:get_ThemingHeader");
			var uirccSlot = Target("UIRethemed.ColonistCard.Card:NextHeaderSlot", args: [typeof(bool)]);   // since 2026-11-30 the layout is in NextHeaderSlot(bool order); () passes false
			if (uirccTheming != null && uirccSlot != null)
			{
				uirccThemingHeader = (Func<bool>)uirccTheming.CreateDelegate(typeof(Func<bool>));
				var uirccSlotOrder = (Func<bool, Rect>)uirccSlot.CreateDelegate(typeof(Func<bool, Rect>));
				uirccNextSlot = () => uirccSlotOrder(false);   // false = a mod button, as UIR's own NextHeaderSlot() passes
				uirccHeaderSlots = AccessTools.Field(uirccSlot.DeclaringType, "headerSlots");
				uirccHeaderEnd = AccessTools.Field(uirccSlot.DeclaringType, "headerEnd");
				if (uirccHeaderSlots?.FieldType != typeof(int) || uirccHeaderEnd?.FieldType != typeof(float))
					Log.Error("[Harmony3StrictCompat] UI Rethemed - Colonist Card: Card.headerSlots / headerEnd are gone, header button tooltips not moved");
				else if (Target("TD_Enhancement_Pack.JumpToSelection:Postfix") is { } tdJump)
					harmony.Patch(tdJump, transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirccTipInLastSlot)));
			}
			// Rows is fingerprinted only: the height worked out below mirrors its 174 px column / 28 px row grid.
			if (Target("UIRethemed.ColonistCard.Card:LaidOutHeight") is { } uirccLaidOut && Target("UIRethemed.ColonistCard.Card:Several") is { } uirccSeveral
				&& Target("UIRethemed.ColonistCard.SelectionCard:Rows") != null)
			{
				uirCardSettings ??= AccessTools.Field(AccessTools.TypeByName("UIRethemed.ColonistCard.UIRethemedColonistCardMod"), "Settings");
				uirccDynamicHeight = AccessTools.Field(AccessTools.TypeByName("UIRethemed.ColonistCard.UIRethemedColonistCardSettings"), "dynamicHeight");
				if (uirCardSettings == null || uirccDynamicHeight?.FieldType != typeof(bool))
					Log.Error("[Harmony3StrictCompat] UI Rethemed - Colonist Card: Settings.dynamicHeight is gone, the card for several selected things keeps its full height");
				else
				{
					harmony.Patch(uirccSeveral, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirccSeveralMeasure)));
					harmony.Patch(uirccLaidOut, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirccSeveralHeight)));
				}
			}
			foreach (var inspectorPart in new[] { "OnGUI", "DrawRow", "DrawThingRow", "DrawHeader", "DrawDivider", "DrawMapInspector", "DrawWorldInspector" })
				if (Target("Verse.CellInspectorDrawer:" + inspectorPart) is { } cellInspector)
					harmony.Patch(cellInspector, transpiler: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(WiderCellInspector)),
						prefix: inspectorPart switch
						{
							"OnGUI" => new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(CellInspectorResize)),
							"DrawRow" => new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(CellInspectorMeasureRow)),
							"DrawHeader" => new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(CellInspectorMeasureHeader)),
							_ => null,
						});
			floorGraphicData = AccessTools.Field(AccessTools.TypeByName("VEF.Graphics.FloorGraphicExtension"), "graphicData");
			if (floorGraphicData != null && Target("Verse.Widgets:GetIconFor", args: [typeof(Thing), typeof(Vector2), typeof(Rot4?), typeof(bool),
					typeof(float).MakeByRefType(), typeof(float).MakeByRefType(), typeof(Vector2).MakeByRefType(), typeof(Color).MakeByRefType(),
					typeof(Material).MakeByRefType()]) is { } thingIcon)
				harmony.Patch(thingIcon, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(FloorGraphicIconScale)));
			BillCountCache.Init(harmony);
			VgeWarcomputerOnlyForGaussGuns.Init(harmony);
			AncientComplexMissionHalfColony.Init(harmony);
			QuietWondersSleepDimRooms.Init(harmony);
			// IsRoofedReplacement is fingerprinted only: it is what reads countVacBarrierAsRoofed.
			if (Target("QuietWonders.QWEffects:Moths") is { } qwMoths
				&& Target("VanillaGravshipExpanded.RoofGrid_Roofed_Patch:IsRoofedReplacement") != null)
			{
				vgeCountVacRoofed = AccessTools.Field(AccessTools.TypeByName("VanillaGravshipExpanded.RoofGrid_Roofed_Patch"), "countVacBarrierAsRoofed");
				if (vgeCountVacRoofed?.FieldType != typeof(bool))
					Log.Error("[Harmony3StrictCompat] Vanilla Gravship Expanded RoofGrid_Roofed_Patch.countVacBarrierAsRoofed is gone, Quiet Wonders moths still gather at lights under vac barrier roofs");
				else
					harmony.Patch(qwMoths, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(QwMothsVacRoofStart)),
						finalizer: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(QwMothsVacRoofEnd)));
			}
			VfeFactoryNoInsertHopperNotBetterStorage.Init(harmony);
			WppFightTargetCheapValidatorMethod.Init(harmony);
			StaleStatReads.Init(harmony);
			BillIngredientSearchCap.Init(harmony);
			OldFloorOutBeforeNewTerrain.Init(harmony);
			SatelliteMinimapKeepsTextureColours.Init(harmony);
			VgeMinifiedCapacitorInspect.Init(harmony);
			VteMinifiedControlUnitInspect.Init(harmony);
			VteCeilingFanAngleWrap.Init(harmony);
			NullifierKeepsGermlineXenotype.Init(harmony);
			UirCompareSameWielder.Init(harmony);
			UirPlantsCavePlantInLight.Init(harmony);
			UirPlantsNoSearchRowCard.Init(harmony);
			Rm2EquipOnlyEquipment.Init(harmony);
			GestaltEngineControlGroups.Init(harmony);
			LivingBondsSkygazeOffSchedule.Init(harmony);
			LivingBondsNoPrisonChairs.Init(harmony);
			WorkGiver_DoBillSplitButchery.Init(harmony);
			ComfortBunnyPhotoAspect.Init(harmony);
			HdRoomScanCountsClaims.Init(harmony);
			ForgetfulMechDeadMechanitor.Init(harmony);
			UirLoadingLongTitleSmallFont.Init(harmony);
			ApexRepairStationCheapTestsFirst.Init(harmony);
			SmytToolsAtPawnHeight.Init(harmony);
			ReachFloodMemo.Init(harmony);
			ModWorkGiverScans.Init(harmony);
			VanillaWorkSearchScans.Init(harmony);
			RightClickMenuScans.Init(harmony);
			TickHotPaths.Init(harmony);
			DoorReachCacheWalk.Init(harmony);
			MeditationFailChecksRate.Init(harmony);
			FightTickWalks.Init(harmony);
			ShamblerPathReuse.Init(harmony);
			TickTrace.Init(harmony, content.RootDir);
			GravcoreSubquestTick.Init(harmony);
			GravshipStaleBoardOrLeave.Init(harmony);
			BbRequestOnStockedMap.Init(harmony);
			UirArchitectTwoLineNames.Init(harmony);
			UirArchitectFoldedOnFirstOpen.Init(harmony);
			UirLabelDrawRoom.Init(harmony);
			AdaptedTextOncePerSecond.Init(harmony);
			NoSampleOnEndedSustainer.Init(harmony);
			NoZeroSeverityDamageHediffs.Init(harmony);
			AcNoBirthInSleeveCasket.Init(harmony);
			AcSleeveChemicalDependency.Init(harmony);
			IpCanUseStyleNoLists.Init(harmony);
			CatalogButtonsInUir.Init(harmony);
			NewSettlementWantForSettlers.Init(harmony);
			KanbanOwnerlessSettings.Init(harmony);
			NoGearForBabies.Init(harmony);
			RfgHumanlikeKindStays.Init(harmony);
			MoTribalAidFromTribe.Init(harmony);
			NoSitesOnVolcano.Init(harmony);
			VefAutoCastValidTarget.Init(harmony);
			HospitalityRogueGuestsHomeOnly.Init(harmony);
			DutifulDropsPsycastStates.Init(harmony);
			BdcLabyrinthExitAfterLoad.Init(harmony);
			ColonyManagerGravshipNags.Init(harmony);
			LoadoutNotDuringRitual.Init(harmony);
			UirAssign.Init();
			LoadoutColumnThemed.Init(harmony);
			PawnColumnWorker_StockUp.Init(harmony);
			AssignApparelColumnWider.Init(harmony);
			FffMechModificationNeedsItems.Init(harmony);
			MineralScannerOff.Init(harmony);
			SkyfallerKeepsUnplacedShuttle.Init(harmony);
			ImpactFloorByFireRate.Init(harmony, content.RootDir);
			MinifiedContentsIdle.Init(harmony);
			MutatorIconsQuietLog.Init(harmony);
			VendingBuyMessageSetting.Init(harmony);
			RanchAverageEggCount.Init(harmony);
			AlphaPrefabsExportToBlueprintsContinued.Init(harmony);
			VefHeavyWeaponUnspawnedDrop.Init(harmony);
			VteSnobArtEndedJob.Init(harmony);
			CrewManifestCandidatesOnly.Init(harmony);
			CrewManifestPerShip.Init(harmony);
			GravshipLaunchStateClearedOnLoad.Init(harmony);
			WorldMapInMotionBuiltOnLoad.Init(harmony);
			WorldMapInMotionTrailOnShip.Init(harmony);
			ToyHandsReplaceFlourishHands.Init(harmony);
			TextSizeCachePerFont.Init(harmony);
			PsychicRitualLastCast.Init(harmony);
			VqeaGeneChoicePawnName.Init(harmony);
			VqeaRejectionOrderFree.Init(harmony);
			HospitalityBedThoughtsPassedBed.Init(harmony);
			HospitalityScoreLeavingMood.Init(harmony);
			TrainingDummyWeaponSkin.Init(harmony);
			FacelessHeadHediffNodes.Init(harmony);
			WeatheringRestoreInCleaningArea.Init(harmony);
		}

		// ---- Altered Carbon + Too Many Mods: Cuirassier belt reload NRE ----
		// Too Many Mods - Compats and Rebalances swaps the Cuirassier belt's VEF shield (CompShieldBubble) for the vanilla
		// CompShield. AC's JobGiver_Reload postfix still reads the VEF comp, gets null and throws on every job search of a
		// pawn wearing the belt. That postfix only adds "charge the belt at a station", which the self-recharging vanilla
		// shield never needs, so skip it while the belt def has no VEF shield (decided once, defs are loaded by then).
		// Same for the "Charge cuirassier belt" right-click option: the job it starts reads the VEF comp too and throws
		// when it starts; skipping the provider leaves its result null, so no option is offered.
		static bool? acBeltVefShield;
		static bool AcBeltReloadOnlyWithVefShield()
		{
			acBeltVefShield ??= DefDatabase<ThingDef>.GetNamedSilentFail("AC_CuirassierBelt")?.comps?
				.Any(c => c.compClass?.FullName == "VEF.Apparels.CompShieldBubble") ?? false;
			return acBeltVefShield.Value;
		}

		// ---- Quiet Wonders + Vanilla Gravship Expanded: no moths under vac barrier roofs ----
		// VGE makes Roofed() false under its vac barrier roof everywhere except the vacuum and collapse checks, so Quiet
		// Wonders takes every lamp and console of a ship under that roof for an outdoor light and swarms it with moths.
		// Turn on VGE's own "count vac barrier as roofed" switch while Quiet Wonders picks its moth lights.
		static FieldInfo vgeCountVacRoofed;
		static void QwMothsVacRoofStart(out bool __state)
		{
			__state = !(bool)vgeCountVacRoofed.GetValue(null);
			if (__state) vgeCountVacRoofed.SetValue(null, true);
		}

		static void QwMothsVacRoofEnd(bool __state)
		{
			if (__state) vgeCountVacRoofed.SetValue(null, false);
		}

		// ---- UI Rethemed - Colonist Card: short card for several selected things (personal tweak) ----
		static FieldInfo uirccDynamicHeight;
		static float uirccRowsTop;
		static int uirccRowsColumns;

		// Several things selected: UI Rethemed keeps the card at its full 308 px and lists the things down one column.
		// SelectionCard.Rows already starts a new column when the height runs out, so a card only as tall as the rows
		// need spreads them over the width. Where the rows start and how many columns fit is taken from the last
		// draw (as UIR's own dynamic height does), so the very first such card is full height for one frame.
		static void UirccSeveralMeasure(Rect inRect, Rect panel, Rect slot)
		{
			uirccRowsTop = (slot.width > 0f ? slot.yMax : panel.y + 32f) + 4f - inRect.y;
			uirccRowsColumns = Mathf.Max(1, Mathf.FloorToInt((inRect.width - 20f) / 174f));
		}

		static void UirccSeveralHeight(IInspectPane pane, ref float __result)
		{
			if (uirccRowsColumns == 0 || pane is not MainTabWindow_Inspect || Find.Selector.NumSelected < 2) return;
			if (uirCardSettings.GetValue(null) is not { } settings || !(bool)uirccDynamicHeight.GetValue(settings)) return;
			int rows = (Find.Selector.NumSelected + uirccRowsColumns - 1) / uirccRowsColumns;
			// 12 = the margins under the rows; 1 spare so rounding at a card scale other than 1 never costs the last row.
			// More rows than the full height holds: unchanged, UIR scrolls.
			__result = Mathf.Min(__result, uirccRowsTop + rows * 28f - 4f + 12f + 1f);
		}

		// ---- Log archive (personal tooling) ----
		// The game keeps only Player.log and Player-prev.log, so a problem from two runs ago (a bill dropped on load)
		// could not be traced. At startup, copy the previous run's logs into Logs/Archive, named by the time that run
		// ended, and keep the newest 30 of each. ponytail: plain copies (3-7 MB each); compress them if the folder grows.
		const int LogArchiveKeep = 30;

		static void ArchivePreviousLogs()
		{
			try
			{
				string dir = Path.GetDirectoryName(Application.consoleLogPath);
				if (dir.NullOrEmpty()) return;
				string archive = Path.Combine(dir, "Archive");
				Directory.CreateDirectory(archive);
				// Hauler's Dream rotates its own log in its constructor, which may run before or after this one, so take
				// both of its files when they were last written before this process started (same run = same file name).
				var started = System.Diagnostics.Process.GetCurrentProcess().StartTime;
				foreach (var (prev, stem) in new[] { ("Player-prev.log", "Player"), ("HaulersDream-debug.log", "HaulersDream"), ("HaulersDream-debug.prev.log", "HaulersDream") })
				{
					var src = new FileInfo(Path.Combine(dir, prev));
					if (!src.Exists || src.LastWriteTime >= started) continue;
					string dest = Path.Combine(archive, $"{stem}-{src.LastWriteTime:yyyy-MM-dd_HHmmss}.log");
					if (!File.Exists(dest)) src.CopyTo(dest);
					foreach (var old in new DirectoryInfo(archive).GetFiles(stem + "-*.log").OrderByDescending(f => f.Name).Skip(LogArchiveKeep))
						old.Delete();
				}
			}
			catch (Exception e)
			{
				Log.Warning("[Harmony3StrictCompat] log archive: " + e.Message);
			}
		}

		// ---- RimPacts: letter titles in title case (personal tweak) ----
		// RimPacts writes its letter titles in sentence case and fills them with lowercase def labels ("Treaty expiring:
		// trade agreement", "World economy: recession"). Any letter whose title matches one of RimPacts' own
		// Rpt_Letter*Label templates (English only) gets title case: every word capitalised except short joining words,
		// and the first word after ':' or a dash always. Def labels keep their lowercase for use inside sentences, and
		// words that do not start with a lowercase letter (tagged names, numbers) are left alone.
		static List<Regex> rptLetterTitles;
		static readonly HashSet<string> titleSmallWords = ["a", "an", "the", "and", "or", "of", "to", "in", "on", "at", "by", "for", "vs", "with", "from", "as"];

		static void RptTitleCaseLetter(Letter let)
		{
			if (let == null || LanguageDatabase.activeLanguage?.folderName != "English") return;
			rptLetterTitles ??= LanguageDatabase.activeLanguage.keyedReplacements
				.Where(kv => kv.Key.StartsWith("Rpt_Letter") && kv.Key.EndsWith("Label") && !kv.Value.value.NullOrEmpty())
				.Select(kv => new Regex("^" + Regex.Replace(Regex.Escape(kv.Value.value), @"\\\{\d+}", ".+") + "$", RegexOptions.Singleline))
				.ToList();
			string label = let.Label.RawText;
			if (label.NullOrEmpty() || !rptLetterTitles.Any(r => r.IsMatch(label))) return;
			var words = label.Split(' ');
			for (int i = 0; i < words.Length; i++)
			{
				string w = words[i];
				bool lead = i == 0 || words[i - 1].EndsWith(":") || words[i - 1] is "—" or "–" or "-";
				if (w.Length == 0 || !char.IsLower(w[0]) || (!lead && titleSmallWords.Contains(w))) continue;
				words[i] = char.ToUpper(w[0]) + w.Substring(1);
			}
			let.Label = string.Join(" ", words);
		}

		// ---- Useful Marks: second info card button on selected things ----
		// Its prefix on MainTabWindow_Inspect.DoInspectPaneButtons redraws vanilla's buttons (info card first) to add the
		// mark button, but only skips vanilla for pawns: for any other single selected thing it draws the info card
		// button and returns true, so vanilla draws another one at the same spot. Plain vanilla stacks them; UI Rethemed's
		// header gives each its own slot, so items and buildings showed two "i". Run Useful Marks' prefix for pawns only;
		// anything else gets vanilla's buttons alone.
		static bool UmInspectButtonsPawnOnly(ref bool __result)
		{
			if (Find.Selector.NumSelected == 1 && Find.Selector.SingleSelectedThing is Pawn) return true;
			__result = true;
			return false;
		}

		// UI Rethemed - Colonist Card header slots, shared by the fixes below.
		internal static Func<bool> uirccThemingHeader;
		internal static Func<Rect> uirccNextSlot;

		// ---- UI Rethemed - Colonist Card: tooltip of a slotted header button left at the game's spot ----
		// A mod button drawn from a DoInspectPaneButtons postfix as Widgets.ButtonImage(rect) + TooltipHandler.TipRegion(rect)
		// (TD Enhancement Pack's "jump to selection" eye) gets its icon moved into a header slot, but the tooltip region
		// stays at the game's coordinates: an invisible "Jump to this object" area over whichever button sits there.
		// The TipRegion call right after the button is sent to the slot handed out last. That slot is rebuilt from
		// Card.headerEnd, which Card.NextHeaderSlot leaves 4 px left of the 24 px slot it just gave (since 2026-11-30
		// slots are no longer evenly spaced: a divider sits between UIR's own order buttons and mod buttons).
		// UIR's own PaneButtonCapture (2026-11-30) moves tooltips only for buttons drawn as GUI.DrawTexture +
		// Widgets.ButtonInvisible; TD's eye is a Widgets.ButtonImage, so this is still needed.
		static FieldInfo uirccHeaderSlots, uirccHeaderEnd;

		static void UirccTipRegion(Rect rect, TipSignal tip)
		{
			if (uirccThemingHeader() && (int)uirccHeaderSlots.GetValue(null) is var slots and > 0)
				rect = new Rect(Mathf.Round((float)uirccHeaderEnd.GetValue(null) + 4f), 0f, 24f, 24f);
			TooltipHandler.TipRegion(rect, tip);
		}

		static IEnumerable<CodeInstruction> UirccTipInLastSlot(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
		{
			var tip = AccessTools.Method(typeof(TooltipHandler), nameof(TooltipHandler.TipRegion), [typeof(Rect), typeof(TipSignal)]);
			var codes = instructions.ToList();
			var calls = codes.Where(c => c.Calls(tip)).ToList();
			if (calls.Count != 1)
				Log.Error($"[Harmony3StrictCompat] header tooltip slot: expected one TipRegion call in {__originalMethod.DeclaringType?.Name}.{__originalMethod.Name}, found {calls.Count}");
			else
				calls[0].operand = AccessTools.Method(typeof(Harmony3StrictCompatMod), nameof(UirccTipRegion));
			return codes;
		}

		// ---- Useful Marks: its two mark widgets (label-in-world checkbox, colour square) sit at a fixed offset from the
		// bottom of Dialog_NamePawn, which lands beside the Title row when renaming a colonist but on top of the last-name
		// "Suggested..." button in the newborn naming dialog (no Title row there). Drawn only when the bottom row is the Title row. ----
		static FieldInfo umNames, umTextboxName;

		static bool UmMarksOnlyBesideTitleRow([HarmonyArgument(2)] Dialog_NamePawn dialog)
		{
			if (dialog == null || umNames.GetValue(dialog) is not IList names || names.Count == 0) return true;
			return (string)umTextboxName.GetValue(names[names.Count - 1]) == "BackstoryTitle";
		}

		// ---- Auto-Cast Specialist Commands + Det's Xenotypes - Stoneborn: auto-cast Stonecall when mining or building ----
		// Auto-Cast only knows the vanilla/SO/VME command AbilityDefs by name. Stonecall (DV_Stonecall, Stoneborn gene
		// ability) is a self-only +30% mining/construction speed buff, so on a mine job hand it to Auto-Cast's own
		// public toil injector, gated by its "Auto-Cast Mining Command" setting (shared, not a separate switch). The same goes for finishing a construction
		// frame (the job ConstructionSpeed drives). The injector casts on the pawn itself
		// when the ability is off cooldown.
		delegate void AcInject(JobDriver driver, ref IEnumerable<Toil> result, AbilityDef def, bool enabled);
		static AcInject acInjectCall;
		static FieldInfo acSettings, acMiningOn;
		static AbilityDef acStonecall;
		static bool acStonecallLooked;

		static AbilityDef Stonecall
		{
			get
			{
				if (!acStonecallLooked) { acStonecall = DefDatabase<AbilityDef>.GetNamedSilentFail("DV_Stonecall"); acStonecallLooked = true; }
				return acStonecall;
			}
		}

		static void AcStonecallWhenWorking(JobDriver __instance, ref IEnumerable<Toil> __result)
		{
			var settings = acSettings.GetValue(null);
			if (Stonecall != null && settings != null) acInjectCall(__instance, ref __result, Stonecall, (bool)acMiningOn.GetValue(settings));
		}

		// Gizmo, as Auto-Cast does for its own commands (its checks list only those defs): right-click on the Stonecall
		// gizmo toggles the shared Mining Command setting instead of casting, and the setting's state shows as
		// Auto-Cast's own check icon in the gizmo's top-right corner.
		static FieldInfo acAutoTex;

		static bool IsStonecall(Command command) => command is Command_Ability ca && ca.Ability?.def != null && ca.Ability.def == Stonecall;

		static bool AcStonecallRightClick(Command __instance, Rect butRect, ref GizmoResult __result)
		{
			var ev = Event.current;
			if (ev == null || ev.button != 1 || ev.type != EventType.MouseDown || !Mouse.IsOver(butRect) || !IsStonecall(__instance)) return true;
			var settings = acSettings.GetValue(null);
			if (settings == null) return true;
			acMiningOn.SetValue(settings, !(bool)acMiningOn.GetValue(settings));
			Verse.Sound.SoundStarter.PlayOneShotOnCamera(SoundDefOf.Tick_Tiny);
			__result = new GizmoResult(GizmoState.Clear);
			return false;
		}

		static void AcStonecallAutoIcon(Command __instance, Rect butRect, GizmoRenderParms parms)
		{
			if (!IsStonecall(__instance)) return;
			var settings = acSettings.GetValue(null);
			if (settings == null || !(bool)acMiningOn.GetValue(settings) || acAutoTex?.GetValue(null) is not Texture2D tex) return;
			float size = parms.shrunk ? 12f : 24f;
			GUI.DrawTexture(new Rect(butRect.xMax - size, butRect.y, size, size), tex);
		}

		static bool AcStonecallNoRightClickCast(Command_Ability __instance, Event ev)
			=> !((ev?.button == 1 || Event.current?.button == 1) && __instance.Ability?.def != null && __instance.Ability.def == Stonecall);

		// ---- VFE Tribals + UI Rethemed - Factions: Cornerstones button in the theme's style ----
		// VFE Tribals draws its Cornerstones button from a postfix on FactionUIUtility.DoWindowContents as a vanilla
		// Widgets.ButtonText at (0, 10) of the Factions window (135 further right with VFE Classical, whose own button
		// takes that spot). UIR Factions keeps a 135 px gap for it in its title bar (TitleBarSpaceDef) but leaves the
		// vanilla look. While the tab is themed, draw it with UIR's own action button (blue, raised, as its faction
		// action buttons) centred in the 40 px title bar that starts 6 px into the window; otherwise VFE's postfix runs.
		static Func<Window, bool> uirFactionsThemed;
		static Func<Rect, string, Texture, Color?, bool, string, GameFont, string, bool, bool, bool> uirThemedButton;
		static Func<string, Texture2D> uirIconFor;
		static Func<Color> uirBlueColor;
		static object vfetIcon;   // object, not Texture: the game's dev-mode check flags Texture statics without StaticConstructorOnStartup
		static Type vfetWindow;
		// Button sized to its label (UIR's ButtonWidth) and the title bar gap resized to match: the def's width is
		// summed once into ModCompat.headerButtonsWidth, so that cache is cleared after the change.
		static Func<string, bool, GameFont, float> uirButtonWidth;
		static FieldInfo uirHeaderWidthCache, uirSpaceWidth;
		static Type uirSpaceDefType;
		static float vfetWidth;

		static bool VfetThemedCornerstones()
		{
			var tab = Find.WindowStack.WindowOfType<MainTabWindow_Factions>();
			if (tab == null || !uirFactionsThemed(tab)) return true;
			vfetIcon ??= uirIconFor("campfire");
			string label = "VFET.Cornerstones".Translate();
			if (vfetWidth == 0f)
			{
				vfetWidth = uirButtonWidth?.Invoke(label, true, GameFont.Small) ?? 120f;
				var space = uirSpaceDefType == null ? null : GenDefDatabase.GetDefSilentFail(uirSpaceDefType, "UIRethemedFactions_VFETribals_Cornerstones", false);
				if (space != null && uirSpaceWidth != null && uirHeaderWidthCache != null)
				{
					uirSpaceWidth.SetValue(space, vfetWidth + 15f);
					uirHeaderWidthCache.SetValue(null, null);
				}
				else vfetWidth = 120f;
			}
			float x = (ModsConfig.IsActive("OskarPotocki.VFE.Classical") ? 135f : 0f) + 12f;
			if (uirThemedButton(new Rect(x, 12f, vfetWidth, 28f), label, (Texture)vfetIcon, uirBlueColor(), true,
				"VFET.CustomizeCornerstones".Translate(), GameFont.Small, null, false, true))
				Find.WindowStack.Add((Window)Activator.CreateInstance(vfetWindow));
			return false;
		}

		// ---- Show Mod Updates + UI Rethemed - Main Bar: icon on the "N updated mods" menu button ----
		// UIR's menu gives icons only to the vanilla options it knows (KnownOptions); other mods' buttons are drawn by
		// MenuWindow.Face with no icon. Match Show Mod Updates' label ("{0} updated mod(s)", with or without its
		// "RimWorld updated" second line, or that line alone; in the active language) and hand Face a Phosphor icon from UIR Core.
		static System.Text.RegularExpressions.Regex smuLabel;
		static LoadedLanguage smuLanguage;
		static object smuIcon;

		static void UirMenuModButtonIcon(string text, ref Texture2D iconTex)
		{
			if (iconTex != null || text.NullOrEmpty()) return;
			if (smuLanguage != LanguageDatabase.activeLanguage)
			{
				smuLanguage = LanguageDatabase.activeLanguage;
				var forms = new List<string>();
				foreach (var key in new[] { "SMU.CurrentUpdate", "SMU.CurrentUpdates" })
					if (smuLanguage.TryGetTextFromKey(key, out var form))
						forms.Add(System.Text.RegularExpressions.Regex.Escape(form.RawText).Replace(@"\{0}", @"\d+"));
				// After a game update SMU appends Environment.NewLine + "SMU.GameUpdated", or shows that line alone
				var game = smuLanguage.TryGetTextFromKey("SMU.GameUpdated", out var gameForm) ? System.Text.RegularExpressions.Regex.Escape(gameForm.RawText) : null;
				var mods = forms.Count == 0 ? null : "(?:" + string.Join("|", forms) + ")" + (game == null ? "" : @"(?:\r?\n" + game + ")?");
				var any = mods == null ? game : game == null ? mods : mods + "|" + game;
				smuLabel = any == null ? null : new System.Text.RegularExpressions.Regex("^(?:" + any + ")$");
			}
			if (smuLabel == null || !smuLabel.IsMatch(text)) return;
			smuIcon ??= uirIconFor("arrow-clockwise");
			iconTex = (Texture2D)smuIcon;
		}

		// ---- UI Rethemed - Main Bar: click the temperature readout to toggle the temperature overlay ----
		// UIR's temperature readout only shows a hover card; its ReadoutFace swallows every mouse-down on the face
		// (MainBar.TakeClick). Before that, a left or right click on a Temperature readout (text or tile) flips the
		// vanilla overlay flag, the same one Heat Map's key binding and outdoor thermometer toggle, with the checkbox sounds.
		static FieldInfo uirReadoutCard;
		static object uirTemperatureCard;

		static void UirTemperatureOverlayClick(Rect face, object[] __args)
		{
			var ev = Event.current;
			if (ev.type != EventType.MouseDown || ev.button > 1 || !Mouse.IsOver(face) || Find.CurrentMap == null) return;
			if (!uirTemperatureCard.Equals(uirReadoutCard.GetValue(__args[1]))) return;
			var settings = Find.PlaySettings;
			settings.showTemperatureOverlay = !settings.showTemperatureOverlay;
			Verse.Sound.SoundStarter.PlayOneShotOnCamera(settings.showTemperatureOverlay ? SoundDefOf.Checkbox_TurnedOn : SoundDefOf.Checkbox_TurnedOff);
			ev.Use();
		}

		// ---- UI Rethemed - Main Bar + TD Enhancement Pack: Shift-click the time speed to end the forced 1x slowdown ----
		// TD's "Shift-click the time controls to stop the forced slowdown" transpiles vanilla TimeControls, which UIR only
		// draws offscreen. Same rule on UIR's controls, behind TD's own setting: Shift-click on the speed tile ends the
		// slowdown (instead of opening the flyout) while one is running; Shift-click on a flyout speed ends it and picks
		// that speed. Combat keeps re-signalling the slowdown, so it can come back, as with TD on vanilla controls.
		// The tile prefix sits on BarControls.Click, not Toggle: since 2026-12-19 Toggle also opens a flyout on hover
		// (speedOnHover, a repaint event), and a click on a flyout that hover opened only marks it clicked.
		static FieldInfo tdSettings, tdStopSlowdown;
		static readonly AccessTools.FieldRef<TimeSlower, int> forceNormalSpeedUntil = AccessTools.FieldRefAccess<TimeSlower, int>("forceNormalSpeedUntil");
		static readonly Action<TimeSpeed> playSpeedSound = AccessTools.MethodDelegate<Action<TimeSpeed>>(AccessTools.Method(typeof(TimeControls), "PlaySoundOf"));

		static bool StopForcedSlowdown()
		{
			if (!Event.current.shift || !(bool)tdStopSlowdown.GetValue(tdSettings.GetValue(null))) return false;
			var tm = Find.TickManager;
			if (!tm.slower.ForcedNormalSpeed) return false;
			forceNormalSpeedUntil(tm.slower) = tm.TicksGame - 1;
			return true;
		}

		static bool UirSpeedTileShiftClick(object[] __args)
		{
			if (Convert.ToInt32(__args[0]) != 1 || !StopForcedSlowdown()) return true; // 1 = Flyout.Speed
			playSpeedSound(Find.TickManager.CurTimeSpeed);
			return false;
		}

		static void UirSpeedFlyoutShiftClick() => StopForcedSlowdown();

		// ---- AdaptiveMealBill + Hauler's Dream: batch-cooked adaptive meals pick their meal kind ----
		// Hauler's Dream swaps the DoBill job for its own batch job, so AMB's chosen sub-recipe (keyed on the old job) is
		// lost, and HD splits the batch by AMB's dummy recipe (any raw food), so a rep can be lopsided (mostly meat, a
		// little veg). AMB's RecoverRecipe then fits none of its three recipes by amount, logs "Could not recover the meal
		// recipe" and cooks the dummy's product. Fall back by kind instead: veg-only or meat-only when every ingredient fits
		// that recipe's filters, else mixed.
		static FieldInfo ambMixed, ambMeat, ambVeg;

		static void AmbRecoverByKind(RecipeDef adaptiveRecipe, List<Thing> ingredients, ref RecipeDef __result)
		{
			if (__result != null || ingredients.NullOrEmpty()) return;
			foreach (var field in new[] { ambVeg, ambMeat })
				if (field.GetValue(adaptiveRecipe) is RecipeDef only
					&& ingredients.All(t => only.ingredients.Any(i => i.filter.Allows(t))))
				{
					__result = only;
					return;
				}
			__result = ambMixed.GetValue(adaptiveRecipe) as RecipeDef;
		}

		// ---- UI Rethemed - Inspector Tabs + Auto Extract Genes: the switch in the Health tab's Care section ----
		// AEG postfixes vanilla HealthCardUtility.DrawOverviewTab, which UIR's themed Health tab replaces. UIR lets mods add
		// Care switches by def (CareSwitchDef: a pawn collection that is "on" and a setter); AEG keeps a per-pawn bool on
		// its comp instead, so these adapt it. The def itself is added by 1.7/Patches/UIRethemed_AutoExtractGenesCare.xml.
		// CareSwitchDef.For shows a switch for every pawn with player settings (animals too); limit this one to the pawns
		// AEG's own checkbox showed for.
		const string AegSwitchDef = "Harmony3StrictCompat_AutoExtractGenes";
		static FieldInfo aegEnabled;
		static Func<Pawn, ThingComp> aegComp;
		public static readonly ICollection<Pawn> AegPawnsOn = new AegEnabledPawns();

		public static void AegSet(Pawn pawn, bool flag)
		{
			if (aegComp?.Invoke(pawn) is { } comp) aegEnabled.SetValue(comp, flag);
		}

		// Colony Manager Redux finishes its starting research (managing spot/desk) in every map's FinalizeInit, on every
		// load, without checking IsFinished. Each call sends vanilla's "ResearchCompleted" signal, which MSS Tweaks counts
		// toward its "reformation points for tech levels" bonus: reloading a save gave free ideology points.
		static void CmrFinishUnlessDone(ResearchManager manager, ResearchProjectDef proj, bool doCompletionDialog, Pawn researcher, bool doCompletionLetter)
		{
			if (!proj.IsFinished)
				manager.FinishProject(proj, doCompletionDialog, researcher, doCompletionLetter);
		}

		// VFE Factory end-of-line splitter (belt in, outputs only to the sides) stops dead when the cell it faces holds a
		// building (a lamp): each item's output is reset after a transfer (cachedSelectedOutput = Invalid), so ForwardCell
		// falls back to the facing cell, which holds no conveyor, and ProcessMovement calls TryDumpItem(facing cell).
		// GetDumpCapability returns CannotDump for any non-refuelable building there, the belt goes Waiting, and the
		// round-robin pick (InitiateTransfer -> SelectNextOutput) is never reached. With an empty floor there it works
		// only because CanDump leads to InitiateTransfer, which picks a side belt; nothing is ever dumped on that cell.
		// A splitter's facing cell is never an output unless it holds a conveyor (IsValidOutput), so pick the next output
		// first and start moving, as the empty-floor path does; if no output can be picked, run the original.
		static AccessTools.FieldRef<object, bool> vffIsSplitter;
		static AccessTools.FieldRef<object, Rot4> vffSelectedOutput;
		static FieldInfo vffState;
		static object vffMoving;
		static MethodInfo vffSelectNext;

		static bool SplitterNoFrontDump(Building __instance)
		{
			if (!vffIsSplitter(__instance) || vffSelectedOutput(__instance).IsValid) return true;
			vffSelectNext.Invoke(__instance, null);
			if (!vffSelectedOutput(__instance).IsValid) return true;
			vffState.SetValue(__instance, vffMoving);
			return false;
		}

		// VFE Factory conveyors ignore Kanban Stockpile's max stack size. A belt that ends at a storage building (or at
		// a stockpile cell) tops the stack there up to the def's stack limit itself (`stackCount +=` in
		// CompleteTransfer; CanTransferToStorage and GetDumpCapability test the same limit), and drops a new stack whole.
		// Kanban only acts on hauling jobs and on Thing.TryAbsorbStack, so a hopper capped at 300 that a belt feeds
		// filled to the full stack (2,469 gold seen), and since a belt also empties the capped hopper it starts from,
		// haulers carried the whole stockpile in, 300 at a time. In those three methods every "def.stackLimit" of a
		// stack lying in storage now reads min(stack limit, Kanban max stack of that storage), and a new stack is
		// placed only up to the cap; the rest waits on the belt, as it already does at a full stack. Storage without a
		// Kanban max stack is untouched. The refill threshold is not applied: a belt tops up whenever there is room.
		// Belt pieces merge what they carry up to the stack limit as well (TryAdd, TransferItemTo and their checks), so
		// with only the storage capped the surplus piled up on the belt piece in front of it (3,639 gold on the
		// underground exit). A stack riding the belt piece that ends at capped storage gets that storage's cap too.
		// The cap carries back along the whole line: every belt piece takes the Kanban max stack of the storage its line
		// ends at (through turns, underground links and splitters; at a splitter the smallest cap of its branches), so
		// a long backed-up line holds one capped stack per piece instead of full stacks on the middle pieces.
		static HdKanbanStackCap.KanbanGet vffKanbanGet;
		static int vffCapReads, vffCapPlaces;
		static Type vffConveyor, vffUnderground, vffEntrance;
		static AccessTools.FieldRef<object, Thing> vffLinked;
		static readonly Dictionary<int, (int tick, int mss)> vffLineMss = new();
		static int vffWalkDepth;

		// Kanban max stack (0 = none) of the storage this belt piece's line ends at.
		// ponytail: answer kept 60 ticks per piece, so a rebuilt line or a changed max stack reaches the belts within a
		// second; hook Kanban's settings-changed event and the conveyor recache if that lag ever shows.
		static int LineMss(Building belt)
		{
			int now = Find.TickManager.TicksGame;
			if (vffLineMss.TryGetValue(belt.thingIDNumber, out var hit) && now - hit.tick is >= 0 and < 60) return hit.mss;
			if (vffWalkDepth >= 256) return 0; // looped line
			if (vffLineMss.Count > 4096) vffLineMss.Clear();
			vffWalkDepth++;
			int mss;
			try { mss = LineMssUncached(belt); }
			finally { vffWalkDepth--; }
			vffLineMss[belt.thingIDNumber] = (now, mss);
			return mss;
		}

		// Next pieces as the mod picks outputs (IsValidOutput): the belt ahead unless it points back at this piece, and
		// a belt to either side that runs across this one and away from it. No belt to go to: the faced cell's storage.
		static int LineMssUncached(Building belt)
		{
			var map = belt.Map;
			if (vffEntrance.IsInstanceOfType(belt))
				return vffLinked(belt) is Building { Spawned: true } exit && exit.Map == map ? LineMss(exit) : 0;
			var ahead = belt.Position + belt.Rotation.FacingCell;
			bool anyBelt = false;
			int best = 0;
			if (BeltAt(ahead, map) is { } next && next.Position + next.Rotation.FacingCell != belt.Position)
			{
				anyBelt = true;
				best = LineMss(next);
			}
			if (!vffUnderground.IsInstanceOfType(belt))
				foreach (var side in new[] { belt.Rotation.Rotated(RotationDirection.Clockwise), belt.Rotation.Rotated(RotationDirection.Counterclockwise) })
				{
					if (BeltAt(belt.Position + side.FacingCell, map) is not { } turn || vffUnderground.IsInstanceOfType(turn)
						|| turn.Rotation != side) continue;
					anyBelt = true;
					int mss = LineMss(turn);
					if (mss > 0 && (best == 0 || mss < best)) best = mss;
				}
			return anyBelt ? best : KanbanMssAt(ahead, map);
		}

		static Building BeltAt(IntVec3 cell, Map map)
		{
			if (!cell.InBounds(map)) return null;
			foreach (var thing in map.thingGrid.ThingsListAt(cell))
				if (vffConveyor.IsInstanceOfType(thing)) return (Building)thing;
			return null;
		}

		static IEnumerable<CodeInstruction> ConveyorKanbanCap(IEnumerable<CodeInstruction> instructions)
		{
			var def = AccessTools.Field(typeof(Thing), nameof(Thing.def));
			var limit = AccessTools.Field(typeof(ThingDef), nameof(ThingDef.stackLimit));
			var place = AccessTools.Method(typeof(GenPlace), nameof(GenPlace.TryPlaceThing), [typeof(Thing), typeof(IntVec3), typeof(Map),
				typeof(ThingPlaceMode), typeof(Action<Thing, int>), typeof(Predicate<IntVec3>), typeof(Rot4?), typeof(int)]);
			var codes = instructions.ToList();
			for (int i = 1; i < codes.Count; i++)
			{
				if (codes[i].LoadsField(limit) && codes[i - 1].LoadsField(def) && codes[i].labels.Count == 0)
				{
					codes[i - 1].opcode = OpCodes.Call;
					codes[i - 1].operand = AccessTools.Method(typeof(Harmony3StrictCompatMod), nameof(KanbanStackCap));
					codes[i].opcode = OpCodes.Nop;
					codes[i].operand = null;
					vffCapReads++;
				}
				else if (codes[i].Calls(place))
				{
					codes[i].operand = AccessTools.Method(typeof(Harmony3StrictCompatMod), nameof(KanbanCappedPlace));
					vffCapPlaces++;
				}
			}
			return codes;
		}

		// One short owner-key string per call inside Kanban's API; only reached for a cell that is storage.
		static int KanbanMssAt(IntVec3 cell, Map map) =>
			cell.InBounds(map) && map.haulDestinationManager.SlotGroupAt(cell)?.Settings?.owner is { } owner
			&& vffKanbanGet(owner, out _, out _, out int mss) ? mss : 0;

		// A stack lying in storage: that storage's cap. A stack riding a belt: the cap of the storage its line ends at.
		static int KanbanStackCap(Thing thing)
		{
			int limit = thing.def.stackLimit;
			int mss = thing.Spawned ? KanbanMssAt(thing.Position, thing.Map)
				: thing.holdingOwner?.Owner is Building { Spawned: true } belt && vffConveyor.IsInstanceOfType(belt) ? LineMss(belt) : 0;
			return mss > 0 ? Math.Min(limit, mss) : limit;
		}

		static bool KanbanCappedPlace(Thing thing, IntVec3 cell, Map map, ThingPlaceMode mode, Action<Thing, int> placedAction,
			Predicate<IntVec3> nearPlaceValidator, Rot4? rot, int squareRadius)
		{
			int cap = KanbanMssAt(cell, map) is > 0 and var mss ? Math.Min(thing.def.stackLimit, mss) : thing.def.stackLimit;
			if (thing.stackCount <= cap) return GenPlace.TryPlaceThing(thing, cell, map, mode, placedAction, nearPlaceValidator, rot, squareRadius);
			var piece = thing.SplitOff(cap);
			if (!GenPlace.TryPlaceThing(piece, cell, map, mode, placedAction, nearPlaceValidator, rot, squareRadius))
				thing.TryAbsorbStack(piece, false);
			return false; // the rest stays on the belt
		}

		// EPrime's Readouts does not show the vanilla resource counter: it scans spawned items and haul-source
		// containers itself (GameCounts.AccumulateMap) and shows that tally. A stack riding a VFE Factory conveyor is
		// neither (not spawned, and a conveyor is no haul source), so belt stock was missing from the readout (306 gold)
		// while the vanilla counter, which VFE Factory extends with belt contents, and Colony Manager had it. After
		// each scan, belt contents are added as stored, unforbidden stock, with VFE Factory's own rules (fresh, not
		// fogged). Stacks inside an underground tunnel stay uncounted, as in the vanilla counter.
		static MethodInfo eprAddSearch;
		static Type eprBeltType;
		static List<ThingDef> eprBeltDefs;
		static readonly Dictionary<ThingDef, int> eprBeltStock = new();

		static void EprCountBeltStock(Map map, object accumulator)
		{
			eprBeltDefs ??= DefDatabase<ThingDef>.AllDefsListForReading.Where(def => def.thingClass != null && eprBeltType.IsAssignableFrom(def.thingClass)).ToList();
			foreach (var beltDef in eprBeltDefs)
				foreach (var belt in map.listerThings.ThingsOfDef(beltDef))
				{
					if (belt.Position.Fogged(map) || (belt as IThingHolder)?.GetDirectlyHeldThings() is not { } held) continue;
					for (int i = 0; i < held.Count; i++)
					{
						var thing = held[i].GetInnerIfMinified();
						if (!thing.def.CountAsResource || thing.IsNotFresh()) continue;
						eprBeltStock.TryGetValue(thing.def, out int count);
						eprBeltStock[thing.def] = count + thing.stackCount;
					}
				}
			// The scan runs every 204 ticks and belts carry a handful of defs, so a reflection call per def is cheap.
			foreach (var stock in eprBeltStock)
				eprAddSearch.Invoke(accumulator, [stock.Key.defName, (int)stock.Key.shortHash, stock.Value, true, false]);
			eprBeltStock.Clear();
		}

		// VFE Farming scarecrow: CompScaresAnimals.ScareAnimals walks map.mapPawns.AllPawns, which also lists pawns that
		// are not spawned (held in a building or container). For such a wild animal in range it asks for a flee cell on
		// its null map: NullReferenceException in CellFinderLoose.GetFleeDestAnimal ("Exception ticking VFE_Scarecrow"),
		// and the animals after it in the list are not scared. Walk only spawned pawns.
		static IEnumerable<CodeInstruction> ScarecrowSpawnedOnly(IEnumerable<CodeInstruction> instructions)
		{
			var all = AccessTools.PropertyGetter(typeof(MapPawns), nameof(MapPawns.AllPawns));
			var spawned = AccessTools.PropertyGetter(typeof(MapPawns), nameof(MapPawns.AllPawnsSpawned));
			int replaced = 0;
			foreach (var code in instructions)
			{
				if (code.Calls(all))
				{
					code.operand = spawned;
					replaced++;
				}
				yield return code;
			}
			if (replaced != 1)
				Log.Error($"[Harmony3StrictCompat] VFE Farming scarecrow: expected one AllPawns call, replaced {replaced}");
		}

		// ---- IMPACT - Combat Overhaul: natural armor of animals, insects and entities can never be breached -------
		// Impact's armor is deterministic: penetration / armor <= 0.5 always deflects. Its way out is the focal breach
		// (each deflect wears the armor on that body part down), but for natural armor the breach is only read and
		// only added when the target is a mechanoid (one `isMechanoid` local). A megaspider, an insect centipede or a
		// nociosphere therefore deflects a weak attacker forever (seen: a hunting animal on a downed insect). Every use
		// of that local that gates the breach now reads true; the two metal-armor effect flags keep the real value.
		static IEnumerable<CodeInstruction> ImpactBreachNaturalArmor(IEnumerable<CodeInstruction> instructions)
		{
			var codes = instructions.ToList();
			var isMech = AccessTools.PropertyGetter(typeof(RaceProperties), nameof(RaceProperties.IsMechanoid));
			int at = codes.FindIndex(c => c.Calls(isMech));
			if (at < 0 || at + 1 >= codes.Count || !codes[at + 1].IsStloc() || codes.FindIndex(at + 1, c => c.Calls(isMech)) >= 0)
			{
				Log.Error("[Harmony3StrictCompat] Impact ArmorDeflection.Prefix: isMechanoid local not found: its mod updated, redo the natural-armor breach fix");
				return codes;
			}
			var local = codes[at + 1].operand;
			if (local == null) { Log.Error("[Harmony3StrictCompat] Impact ArmorDeflection.Prefix: isMechanoid local has no operand, natural-armor breach fix skipped"); return codes; }
			bool Loads(CodeInstruction c) => c.IsLdloc() && Equals(c.operand, local);
			int gates = 0, kept = 0, flags = 0;
			for (int i = at + 2; i < codes.Count; i++)
			{
				if (Loads(codes[i]))
				{
					if (i + 1 < codes.Count && codes[i + 1].opcode == OpCodes.Stind_I1) { kept++; continue; }   // deflectedByMetalArmor = isMechanoid
					codes[i].opcode = OpCodes.Ldc_I4_1;
					codes[i].operand = null;
					gates++;
				}
				else if (flags == 0 && codes[i].opcode == OpCodes.Ldc_I4_1 && i > 0 && codes[i - 1].IsLdarg() && i + 1 < codes.Count && codes[i + 1].opcode == OpCodes.Stind_I1)
				{
					codes[i].opcode = OpCodes.Ldloc_S;   // diminishedByMetalArmor = isMechanoid (was true inside the mech-only branch)
					codes[i].operand = local;
					flags++;
				}
			}
			if (gates != 3 || kept != 1 || flags != 1)
				Log.Error($"[Harmony3StrictCompat] Impact ArmorDeflection.Prefix: expected 3 breach gates, 1 kept flag and 1 diminished flag, got {gates}/{kept}/{flags}: its mod updated, check the natural-armor breach fix");
			return codes;
		}

		static IEnumerable<CodeInstruction> CmrStartResearchOnce(IEnumerable<CodeInstruction> instructions)
		{
			var finish = AccessTools.Method(typeof(ResearchManager), nameof(ResearchManager.FinishProject));
			int replaced = 0;
			foreach (var code in instructions)
			{
				if (code.Calls(finish))
				{
					code.opcode = OpCodes.Call;
					code.operand = AccessTools.Method(typeof(Harmony3StrictCompatMod), nameof(CmrFinishUnlessDone));
					replaced++;
				}
				yield return code;
			}
			if (replaced != 1)
				Log.Error($"[Harmony3StrictCompat] Colony Manager starting research: expected one FinishProject call, replaced {replaced}");
		}

		// Flourish + Muzzle Flash: both drew a flash on every shot. Muzzle Flash only covers guns that carry its
		// MuzzleFlashProps extension (vanilla and its add-on packs), with art made for each gun; Flourish's generic
		// bloom and flash now stay off for those guns and still cover every other gun.
		static Type mfProps;
		static void FlSkipMuzzleFlashGuns(Pawn pawn, ref bool __result)
		{
			if (__result && pawn?.equipment?.Primary?.def.modExtensions is { } extensions && extensions.Any(e => mfProps.IsInstanceOfType(e)))
				__result = false;
		}

		// VE pipe networks (PipeSystem): taps and drains are plain one-cell Building_Storage. A tap's "max" only caps what
		// it makes from the network, so haulers filled taps to the item's stack limit; Hauler's Dream "haul to stack" even
		// prefers the tap (always a partial stack) over the drain next to it. A drain only feeds the network while its
		// tanks have room, so with full tanks it became a pile. Now a tap accepts only its own output already on its cell,
		// up to the set max (a bigger stack gets hauled off, to the drain). A drain is storage only while its network
		// has free storage: when the tanks are full, nothing is hauled onto it and what sits on it is hauled off to
		// ordinary storage (even lower priority); once room frees up, that storage feeds the drain again.
		// Two checks, both per cell, so linked taps ("Link storage", where the settings belong to the StorageGroup and
		// not to a building) work too; a linked group otherwise shuttled one tap's output onto the other tap:
		//  - destination: StoreUtility.IsGoodStoreCell, which vanilla's search and Hauler's Dream ask for every
		//    candidate cell. A tap cell takes only the stack already on it, up to the max; a drain cell takes items once
		//    its network has room for the stack or at least DrainMinTrip items (no trickle of tiny hauls), and the haul
		//    is sized to that room (PipeDrainSpaceLeft below), so nothing is left on the drain to be hauled back off.
		//  - stored or not: StorageSettings.AllowedToAccept (behind IsInValidStorage). A stack on a tap above its max,
		//    or on a drain whose network is full, counts as unstored, so it gets hauled off; the search above then
		//    cannot pick the same cell again.
		//  - target check: StoreUtility.IsValidStorageFor, the same cell rule. Vanilla's merge job (WorkGiver_Merge) only
		//    asks this: with linked taps it carried one tap's output onto the other tap's (20 on one, refill on the
		//    other, the 20 off to the drain, and again). It is also the drop-time check of a haul.
		static void PipeTapDrainCell(IntVec3 c, Map map, Thing t, ref bool __result) => __result = PipeCellTakes(c, map, t, __result);
		static void PipeTapDrainValidCell(IntVec3 c, Map map, Thing storable, ref bool __result) => __result = PipeCellTakes(c, map, storable, __result);

		// ponytail: fixed minimum trip; half a stack limit was too big under Ogre Stack (a 663 chemfuel stack never fit 514 free).
		const int DrainMinTrip = 50;

		static bool PipeCellTakes(IntVec3 c, Map map, Thing t, bool vanilla)
		{
			if (!vanilla || t == null || c.GetEdifice(map) is not Building_Storage b || !PipeTapsAndDrains.Watched(b.def, out bool tap))
				return vanilla;
			bool onCell = t.Spawned && t.Position == c;
			return tap ? onCell && t.stackCount <= PipeTapsAndDrains.TapMax(b, t.def.stackLimit)
				: PipeTapsAndDrains.DrainHasRoom(b, onCell ? 1 : Math.Min(t.stackCount, DrainMinTrip));
		}

		// A drain cell offers only what its network can still absorb, so vanilla's haul count (HaulToCellStorageJob sums
		// GetItemStackSpaceLeftFor over the target cells) and Hauler's Dream's space count carry no more than that.
		static void PipeDrainSpaceLeft(IntVec3 c, Map map, ref int __result)
		{
			if (__result > 0 && c.GetEdifice(map) is Building_Storage b && PipeTapsAndDrains.Watched(b.def, out bool tap) && !tap)
				__result = Math.Min(__result, PipeTapsAndDrains.DrainFreeItems(b));
		}

		static void PipeTapOverMaxUnstored(StorageSettings __instance, Thing t, ref bool __result)
		{
			if (__result && t is { Spawned: true } && t.Position.GetEdifice(t.Map) is Building_Storage b && b.GetStoreSettings() == __instance
				&& PipeTapsAndDrains.Watched(b.def, out bool tap))
				__result = tap ? t.stackCount <= PipeTapsAndDrains.TapMax(b, t.def.stackLimit) : PipeTapsAndDrains.DrainHasRoom(b, 1);
		}

		// ---- Hospitality: nobles shop for food their title accepts ------------------------------------------------
		// JoyGiver_BuyFood qualifies any nutritious item (JoyGiver_BuyStuff.CanEat) and ranks by FoodOptimality, which
		// knows nothing of royal titles. A conceited Duke (lavish meals only) bought legendary cheese and simple meals,
		// would not eat them, and got GuestHasNoFood; GetRequiresFoodFactor counted that same food as "carrying
		// enough", so he stopped shopping for more. CanEat feeds both, so food vanilla calls inappropriate for the
		// title (FoodUtility.InappropriateForTitle; starving guests excepted) no longer counts as edible there.
		static void HospTitleFood(Thing thing, Pawn pawn, ref bool __result)
		{
			if (__result && FoodUtility.InappropriateForTitle(thing.def, pawn, allowIfStarving: true))
				__result = false;
		}

		// The pick itself never asks CanEat: both shopping JoyGiverDefs (BuyFood, BuyStuff) run the base
		// JoyGiver_BuyStuff, whose Qualifies is only the def's requestGroup, and Likey ranks food by FoodOptimality.
		// With the fix above a dominus carrying only cheese counts as having no food, so he kept buying food he would
		// not eat until his silver ran out (2026-11-24: 11 legendary cheese and 10 simple meals, 7 silver left,
		// GuestHasNoFood). Food the title rejects is no candidate at all; starving guests still may buy it.
		static void HospTitleFoodQualifies(Thing thing, Pawn pawn, ref bool __result)
		{
			if (__result && thing.def.IsNutritionGivingIngestible && FoodUtility.InappropriateForTitle(thing.def, pawn, allowIfStarving: true))
				__result = false;
		}

		// ---- Non Uno Pinata: no weapon drop when a pawn loses manipulation -----------------------------------------
		// NUP replaces the gear drop in MakeDowned with its own "downed: drop equipment" settings, but vanilla
		// Pawn_HealthTracker.CheckForStateChange drops the primary weapon on its own whenever a still-standing pawn can
		// no longer manipulate (toxic buildup on its way to downed, lost arms). A Hospitality guest walking into the
		// burn room dropped her mace there on 2026-11-24 although both NUP downed options were off. That one drop now
		// follows the same NUP setting as a downed pawn of that kind (colonist or not); the pawn keeps the weapon
		// equipped otherwise. Kind-destroys-gear, containers and caravans keep vanilla's handling.
		static FieldInfo nupPlayerDownedDropEquipment, nupNonplayerDownedDropEquipment;

		static IEnumerable<CodeInstruction> NupNoManipulationDropTranspiler(IEnumerable<CodeInstruction> instructions)
		{
			var drop = AccessTools.Method(typeof(Pawn_EquipmentTracker), nameof(Pawn_EquipmentTracker.TryDropEquipment));
			int replaced = 0;
			foreach (var code in instructions)
			{
				if (code.Calls(drop))
				{
					code.opcode = OpCodes.Call;
					code.operand = AccessTools.Method(typeof(Harmony3StrictCompatMod), nameof(NupDropUnlessKept));
					replaced++;
				}
				yield return code;
			}
			if (replaced != 1)
				Log.Error($"[Harmony3StrictCompat] Pawn_HealthTracker.CheckForStateChange has {replaced} TryDropEquipment calls (expected 1): the game updated, redo the Non Uno Pinata weapon drop fix");
		}

		static bool NupDropUnlessKept(Pawn_EquipmentTracker tracker, ThingWithComps eq, out ThingWithComps resultingEq, IntVec3 pos, bool forbid)
		{
			var field = tracker.pawn.IsColonistPlayerControlled ? nupPlayerDownedDropEquipment : nupNonplayerDownedDropEquipment;
			if (!(bool)field.GetValue(null))
			{
				resultingEq = null;
				return false;
			}
			return tracker.TryDropEquipment(eq, out resultingEq, pos, forbid);
		}

		// ---- [Og] Repair Your Gear: repair worn apparel before swapping it for a spare ------------------------------
		// Vanilla JobGiver_OptimizeApparel scores worn apparel by hit points, so a damaged masterwork cloak loses to an
		// excellent spare in storage and the pawn swaps it (2026-11-24: a colonist stepped off a shuttle and went
		// straight for the spare). The swap sits in the think tree ahead of work, where Repair Your Gear's WorkGiver
		// lives, so the repair never got a turn. When the wear job would replace a worn item that Repair Your Gear
		// would repair (below its "repair below" percentage) and the pawn has the Repair Gear work type on, the pawn
		// gets Repair Your Gear's own repair job instead. Its follow-up jobs repair to full; the next apparel check
		// then compares the repaired item, so a real upgrade is still worn. If a redirect made no progress on the same
		// item within an hour (no material, repair failed), the swap goes ahead.
		static FieldInfo rygSettings, rygRepairBelow;
		static WorkGiverDef rygGiver;
		static readonly Dictionary<int, (int item, int hp, int tick)> rygRedirects = new();

		static void RygRepairBeforeSwap(Pawn pawn, ref Job __result)
		{
			if (__result?.def != JobDefOf.Wear || __result.targetA.Thing is not Apparel spare || pawn.apparel == null || pawn.workSettings == null)
				return;
			rygGiver ??= DefDatabase<WorkGiverDef>.GetNamedSilentFail("OgRepairGear");
			if (rygGiver == null || !pawn.workSettings.WorkIsActive(rygGiver.workType))
				return;
			int below = rygSettings.GetValue(null) is { } settings ? (int)rygRepairBelow.GetValue(settings) : 100;
			Apparel worn = null;
			foreach (var ap in pawn.apparel.WornApparel)
				if (!ApparelUtility.CanWearTogether(spare.def, ap.def, pawn.RaceProps.body) && ap.def.useHitPoints && ap.MaxHitPoints > 0
					&& ap.HitPoints * 100 < ap.MaxHitPoints * below
					&& (worn == null || ap.HitPoints * worn.MaxHitPoints < worn.HitPoints * ap.MaxHitPoints))
					worn = ap;
			if (worn == null)
				return;
			int now = Find.TickManager.TicksGame;
			(int item, int hp, int tick) last;
			bool redirected;
			lock (rygRedirects) redirected = rygRedirects.TryGetValue(pawn.thingIDNumber, out last);   // job decisions may run off the main thread
			if (redirected && last.item == worn.thingIDNumber
				&& worn.HitPoints <= last.hp && now - last.tick < GenDate.TicksPerHour)
				return;
			var repair = rygGiver.Worker.NonScanJob(pawn);
			if (repair == null)
				return;
			lock (rygRedirects) rygRedirects[pawn.thingIDNumber] = (worn.thingIDNumber, worn.HitPoints, now);
			__result = repair;
		}

		// ---- ReplaceLib: recipes on different benches treated as duplicates ----
		// ReplaceLib removes "duplicate" recipes after every game load (Game.FinalizeInit postfix, Utils.ProcessRecipes):
		// same label, one product of the same thing and count, and RecipeUsersAreSame. That compares only recipeUsers, which
		// is null for any recipe its bench lists in its own <recipes>, so Fortifications' lathe "make component"
		// (FT_Make_ComponentIndustrial, 20 steel) counted as a duplicate of vanilla's fabrication bench "make component" and
		// was removed from the DefDatabase. Bills already loaded kept working, but saving and loading again in the same
		// session hit "Could not load reference to Verse.RecipeDef named FT_Make_ComponentIndustrial" and dropped the bill
		// (three lost lathe bills, 2026-11-13 to 11-17). Compare the benches that actually offer each recipe instead.
		static void RlSameBenchesOnly(RecipeDef recipeA, RecipeDef recipeB, ref bool __result)
		{
			if (__result && (recipeA.recipeUsers == null || recipeB.recipeUsers == null))
				__result = new HashSet<ThingDef>(recipeA.AllRecipeUsers).SetEquals(recipeB.AllRecipeUsers);
		}

		// Leo - Events + Biomes! Caverns (personal tweak): the "unexpected mineral seams" cave is a pocket map whose
		// generator fixes the vanilla Underground biome. Pick one of two Caverns biomes for each new cave, so
		// its terrain, fungi and plants, weather and wildlife come from that biome. The tile copies the biome at
		// generation, so an existing cave keeps its own. Caverns' stalagmite/crystal gen steps are added in XML.
		static readonly string[] cavernBiomes = ["BMT_FungalForest", "BMT_CrystalCaverns"];   // not BMT_EarthenDepths: constant 95 C since 2026-12-12, overrides the cave's own 15 C
		static void LeoSeamsRandomCavern(MapGeneratorDef generatorDef)
		{
			if (generatorDef?.defName == "LE_MineralSeams" && generatorDef.pocketMapProperties != null
				&& cavernBiomes.Select(DefDatabase<BiomeDef>.GetNamedSilentFail).Where(b => b != null).TryRandomElement(out var biome))
				generatorDef.pocketMapProperties.biome = biome;
		}

		// Vanilla GenStep_Terrain deletes rock on lava (supportsRock false) and then strips roofs that would be
		// unsupported, which leaves the middle of a lava pool open to the sky. Right for a surface map, but the cave is
		// underground: the first Earthen Depths cave (2026-11-12) had 92 open cells, so its room read "Unroofed (92)".
		// Put the generator's rock roof back on every open cell.
		static void LeoSeamsRoofLava(MapGeneratorDef generatorDef, Map __result)
		{
			if (__result == null || generatorDef?.defName != "LE_MineralSeams") return;
			var roof = generatorDef.roofDef ?? RoofDefOf.RoofRockThick;
			foreach (var cell in __result.AllCells)
				if (!cell.Roofed(__result))
					__result.roofGrid.SetRoof(cell, roof);
		}

		// Vanilla WildAnimalSpawner.CommonalityOfAnimalNow reads Find.WorldGrid[map.Tile] (pollution, coast, tile
		// mutators). A pocket map has no world tile, so it threw "Index was out of range" on every spawn try once a cave
		// had a biome with wildlife (vanilla Underground has animal density 0; Caverns biomes do not). On pocket maps
		// weigh animals by the biome alone.
		static readonly AccessTools.FieldRef<WildAnimalSpawner, Map> spawnerMap = AccessTools.FieldRefAccess<WildAnimalSpawner, Map>("map");
		static bool PocketMapAnimalCommonality(WildAnimalSpawner __instance, PawnKindDef def, IntVec3 loc, ref float __result)
		{
			var map = spawnerMap(__instance);
			if (map == null || !map.IsPocketMap) return true;
			__result = def.RaceProps.waterSeeker && !map.terrainGrid.AnyWaterCells ? 0f : map.BiomeAt(loc).CommonalityOfAnimal(def);
			return false;
		}

		// The "need research project" alerts cast the research tab's window to MainTabWindow_Research to pick a tab.
		// Nice Research Tab replaces that window, so clicking the alert threw InvalidCastException (UI Rethemed -
		// Notifications then stopped drawing alerts under the gizmos until restart, 2026-11-12). With a replaced window
		// just open the research tab.
		static bool ResearchAlertOpenTab()
		{
			if (MainButtonDefOf.Research.TabWindow is MainTabWindow_Research) return true;
			Find.MainTabsRoot.SetCurrentTab(MainButtonDefOf.Research);
			return false;
		}

		// Smart Deconstruct cancels a mine job that would bring down a thick roof and removes the target's Mine
		// designation, but looks only for Mine. Ore marked with Odyssey's vein designation (MineVein, which also hands
		// out Mine jobs) kept its designation, so the work giver re-issued the job at once: "started 10 jobs in one tick"
		// and a "cannot mine" message per tick (compressed gold in Leo's cave, 2026-11-12). Fall back to MineVein.
		static void SdVeinDesignation(Thing b, DesignationDef def, Map map, ref Designation __result)
		{
			if (__result == null && def == DesignationDefOf.Mine && DesignationDefOf.MineVein != null && b != null && map != null)
				__result = map.designationManager.DesignationAt(b.Position, DesignationDefOf.MineVein);
		}

		// A ritual's finished obligation can land in completedObligations twice (seen with VFE Tribals' advance-to-spacer
		// ritual, 2026-11-12). Both copies are deep-saved with the same ID, so every load logged "An item with the same
		// key has already been added. Key: RitualObligation_30". Save each finished obligation once.
		static void RitualSaveCompletedOnce(Precept_Ritual __instance)
		{
			if (Scribe.mode == LoadSaveMode.Saving && __instance.completedObligations is { Count: > 1 } done)
			{
				var seen = new HashSet<int>();
				done.RemoveAll(o => o != null && !seen.Add(o.ID));
			}
		}

		static void AegCareSwitchFor(Def __instance, Pawn pawn, ref bool __result)
		{
			if (__result && __instance.defName == AegSwitchDef) __result = aegComp(pawn) != null;
		}

		// UIR only asks Contains (CareSwitchDef.IsOn); nothing enumerates or edits it.
		sealed class AegEnabledPawns : ICollection<Pawn>
		{
			public bool Contains(Pawn pawn) => aegComp?.Invoke(pawn) is { } comp && (bool)aegEnabled.GetValue(comp);
			public int Count => 0;
			public bool IsReadOnly => true;
			public void Add(Pawn item) => throw new NotSupportedException();
			public void Clear() => throw new NotSupportedException();
			public bool Remove(Pawn item) => throw new NotSupportedException();
			public void CopyTo(Pawn[] array, int arrayIndex) { }
			public IEnumerator<Pawn> GetEnumerator() => Enumerable.Empty<Pawn>().GetEnumerator();
			IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
		}

		// ---- UI Rethemed - Notifications: the top-left messages drawn as rows in its notification stack ----
		// UIR restyles letters, conditions and alerts into one column but leaves the game's transient messages
		// (Messages.MessagesDoGUI) as plain text in the top-left; its own patch there only shifts them sideways when
		// its column sits top-left. While a game is loaded and the column is bottom-right, middle-right (the default
		// since 2026-11-13) or top-right, draw each live message as a StatusRow, the widget its alert rows use, next to the alerts:
		// bottom-right stacked upward from their top (LetterStack.LastTopY - AlertsReadout.AlertsHeight), middle-right and
		// top-right hanging below their bottom (LastTopY, set by UIR's Placement.EndLetters), newest nearest the alerts. Colour and icon come from UIR's own four kinds, so they match the alert rows below. Behaviour is
		// vanilla Message.Draw: left-click jumps or opens the quest, right-click dismisses (with UIR's card click sound), hover highlights the target
		// and shows UIR's own hover card as its alerts do (HoverCard.DrawPlaced beside the column, at once, no tooltip
		// delay: a header, its rule, then the body) in the row's colour, the header naming the message type (English,
		// message types carry no label) and the body the full text; a Flash() reads as the row's hover glow. ponytail: no 0.6 s fade-out (StatusRow sets its own colours), rows
		// vanish at expiry as UIR's alerts do. Any other column position leaves the game's messages alone.
		// Vanilla keeps a message 13 s; in a stack of five the last ones were gone before they were read, so add
		// 17 s (30 s total), and a hovered row restarts its timer so it never vanishes under the cursor.
		const float UirRowHeight = 24f, UirRowStep = 26f, UirStackGap = 10f, UirMessageExtraLife = 17f;
		static MethodInfo uirRowDrawCall, uirPositionCall;
		static Func<string, float> uirRowWidthCall;
		static Func<float, float> uirColumnXCall;
		static Func<Rect, int, bool, float> uirHoverCall;
		static int uirBottomRight, uirMiddleRight, uirTopRight;
		static Type uirMinimapType;
		static bool uirTileFeatures;
		const int AbTileFeaturesWindowId = -32520; // Alpha Biomes' ImmediateWindow 32520 ("Features in this tile:"); WindowStack stores immediate ids negated

		// UIR's top-right column starts 12 px from the top (lower only under colonist portraits or the learning helper)
		// and knows nothing of windows in the top-right corner, which then cover its top: Satellite Minimap's window,
		// and on the world map Alpha Biomes' "Features in this tile:" panel (an immediate window at the screen's top
		// right while a tile with mutators is selected). Start below whichever is open. ponytail: assumes the minimap
		// sits in the top-right corner (the user's layout); a minimap moved elsewhere still pushes the column down by
		// its bottom edge.
		static void UirTopRightUnderWindows(ref float __result)
		{
			if ((int)uirPositionCall.Invoke(null, null) != uirTopRight) return;
			foreach (var window in Find.WindowStack.Windows)
				if (window.GetType() == uirMinimapType || uirTileFeatures && window.ID == AbTileFeaturesWindowId && window is ImmediateWindow)
					__result = Mathf.Max(__result, window.windowRect.yMax + 10f);
		}

		// Satellite Minimap files colony mechanoids under "Colonists" (Feed.GatherCore: IsColonist || IsColonyMech) and
		// Feed.Add draws at most 50 markers per class, so a colony with many mechs shows "Colonists (95)" and the pawns
		// past the 50th (in map spawn-list order) get no dot at all. Personal tweak: a "Mechanoids" row under Colonists
		// in the layers menu. Unchecked, GatherCore never sees colony mechs (no dot, not counted). The row is a
		// sub-filter: mechs still need Colonists checked. The setting is saved in the minimap's own settings file.
		// The per-class cap goes from 50 to 250 so that checked rows show every pawn they count.
		// GatherCore also files every predator animal under "Predators" whatever its faction, so the colony's own
		// hunting animals got the big outlined threat dot and could not be hidden apart from wild predators. A colony
		// predator now counts as a colony animal (colony animal colour); a manhunting one is still a hostile.
		// "Predators" is left with the wild and other factions' ones.
		// GatherCore shows colony animals and wildlife on one switch (showWildlife, read once per class). Colony
		// animals get their own: a "Colony animals" row under Colonists, independent of every other row, and the
		// "Wildlife & animals" row becomes "Wildlife" with the wild count alone.
		// Vehicle Framework vehicles are pawns of the player faction that are neither colonists nor animals, so
		// GatherCore files them under "Colonists" too: five parked cars read as five people in the garage. With
		// Vehicle Framework active they get a "Vehicles" row next to Mechanoids, handled the same way. Only the
		// colony's own vehicles: another faction's vehicle stays under Hostiles or Friendlies.
		const int SmMarkerCap = 250;
		static bool smShowMechs = true, smShowColonyAnimals = true, smShowVehicles = true;
		static Type smVehicleType;
		static bool SmOurVehicle(Pawn pawn) => smVehicleType != null && pawn.Faction == Faction.OfPlayer && smVehicleType.IsInstanceOfType(pawn);
		static MethodInfo smToggleCall;
		static FieldInfo smCountsField;
		static readonly List<Pawn> smPawnsNoMechs = [];
		static void SmExposeShowMechs()
		{
			Scribe_Values.Look(ref smShowMechs, "h3sc_showMechs", true);
			Scribe_Values.Look(ref smShowColonyAnimals, "h3sc_showColonyAnimals", true);
			Scribe_Values.Look(ref smShowVehicles, "h3sc_showVehicles", true);
		}
		static bool SmShowColonyAnimals(object minimapSettings) => smShowColonyAnimals;
		static IReadOnlyList<Pawn> SmPawnsToMark(MapPawns pawns)
		{
			var all = pawns.AllPawnsSpawned;
			if (smShowMechs && (smShowVehicles || smVehicleType == null)) return all;
			smPawnsNoMechs.Clear();
			for (int i = 0; i < all.Count; i++)
				if ((smShowMechs || !all[i].IsColonyMech) && (smShowVehicles || !SmOurVehicle(all[i]))) smPawnsNoMechs.Add(all[i]);
			return smPawnsNoMechs;
		}
		static FloatMenu SmLayersMenu(List<FloatMenuOption> options)
		{
			string colonists = "SM_TglColonists".Translate().Resolve();
			int at = options.FindIndex(o => o.Label.Contains(colonists));
			if (at >= 0 && Find.CurrentMap is { } map)
			{
				var counts = (int[])smCountsField.GetValue(null); // 0 colonists (and shown mechs and vehicles), 3 wildlife, 4 colony animals
				int mechs = map.mapPawns.SpawnedColonyMechs.Count, vehicles = 0;
				if (smVehicleType != null)
					foreach (var pawn in map.mapPawns.AllPawnsSpawned)
						if (SmOurVehicle(pawn) && !pawn.Position.Fogged(map)) vehicles++;
				// Counts[0] holds colonists plus the shown mechs and vehicles: show the colonists alone
				int others = (smShowMechs ? mechs : 0) + (smShowVehicles ? vehicles : 0);
				if (others > 0)
					options[at].Label = options[at].Label.Replace($"({counts[0]})", $"({Math.Max(0, counts[0] - others)})");
				options.Insert(at + 1, SmSubRow($"Mechanoids ({mechs})", smShowMechs, v => smShowMechs = v));
				if (smVehicleType != null)
					options.Insert(++at + 1, SmSubRow($"Vehicles ({vehicles})", smShowVehicles, v => smShowVehicles = v));
				options.Insert(at + 2, SmSubRow($"{"SM_ColColonyAnimal".Translate().Resolve()} ({counts[4]})", smShowColonyAnimals, v => smShowColonyAnimals = v));
				string wildlifeRow = $"{"SM_TglWildlife".Translate().Resolve()} ({counts[3] + counts[4]})";
				if (options.Find(o => o.Label.Contains(wildlifeRow)) is { } wildlife)
					wildlife.Label = wildlife.Label.Replace(wildlifeRow, $"{"SM_ColWildlife".Translate().Resolve()} ({counts[3]})");
			}
			return new FloatMenu(options);
		}
		// A row made by the minimap's own Toggle (flips the flag, writes its settings, refreshes the markers), indented.
		static FloatMenuOption SmSubRow(string label, bool on, Action<bool> set)
		{
			var row = (FloatMenuOption)smToggleCall.Invoke(null, [label, on, set]);
			row.Label = "    " + row.Label;
			return row;
		}
		static bool SmPredatorNotOurs(bool predator, Pawn pawn) => predator && pawn.Faction != Faction.OfPlayer;
		static IEnumerable<CodeInstruction> SmGatherWithoutMechs(IEnumerable<CodeInstruction> instructions) =>
			SmColonyPredatorsAsAnimals(SmSwap(instructions, "pawn list read", code => code.Calls(AccessTools.PropertyGetter(typeof(MapPawns), nameof(MapPawns.AllPawnsSpawned))),
				new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Harmony3StrictCompatMod), nameof(SmPawnsToMark)))));
		// "raceProps.predator" becomes "SmPredatorNotOurs(raceProps.predator, pawn)"; the pawn is loaded the way
		// GatherCore loads it for its own "pawn.RaceProps" read just before.
		static IEnumerable<CodeInstruction> SmColonyPredatorsAsAnimals(IEnumerable<CodeInstruction> instructions)
		{
			var raceProps = AccessTools.PropertyGetter(typeof(Pawn), nameof(Pawn.RaceProps));
			var predator = AccessTools.Field(typeof(RaceProperties), nameof(RaceProperties.predator));
			var showWildlife = Harmony3StrictCompatMod.FieldByName("SatelliteMinimap.MinimapSettings:showWildlife");
			CodeInstruction previous = null, loadPawn = null;
			int patched = 0, wildlifeReads = 0;
			foreach (var code in instructions)
			{
				if (code.Calls(raceProps) && previous != null && previous.IsLdloc()) loadPawn = previous;
				// the class switch reads showWildlife twice: first for wildlife (class 3), then for colony animals (class 4)
				if (code.LoadsField(showWildlife) && ++wildlifeReads == 2)
				{
					code.opcode = OpCodes.Call;
					code.operand = AccessTools.Method(typeof(Harmony3StrictCompatMod), nameof(SmShowColonyAnimals));
				}
				yield return code;
				if (loadPawn != null && code.LoadsField(predator))
				{
					yield return new CodeInstruction(loadPawn.opcode, loadPawn.operand);
					yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Harmony3StrictCompatMod), nameof(SmPredatorNotOurs)));
					patched++;
				}
				previous = code;
			}
			if (patched != 1)
				Log.Error($"[Harmony3StrictCompat] Satellite Minimap: expected one predator check after the pawn's RaceProps read, patched {patched}");
			if (wildlifeReads != 2)
				Log.Error($"[Harmony3StrictCompat] Satellite Minimap: expected two showWildlife reads in the class switch, found {wildlifeReads}");
		}
		static IEnumerable<CodeInstruction> SmRaiseMarkerCap(IEnumerable<CodeInstruction> instructions) =>
			SmSwap(instructions, "marker cap of 50", code => code.LoadsConstant(50), new CodeInstruction(OpCodes.Ldc_I4, SmMarkerCap));
		static IEnumerable<CodeInstruction> SmLayersMenuWithMechs(IEnumerable<CodeInstruction> instructions) =>
			SmSwap(instructions, "FloatMenu construction", code => code.opcode == OpCodes.Newobj && Equals(code.operand, AccessTools.Constructor(typeof(FloatMenu), [typeof(List<FloatMenuOption>)])),
				new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Harmony3StrictCompatMod), nameof(SmLayersMenu))));
		static IEnumerable<CodeInstruction> SmSwap(IEnumerable<CodeInstruction> instructions, string what, Func<CodeInstruction, bool> match, CodeInstruction with)
		{
			int swapped = 0;
			foreach (var code in instructions)
			{
				if (match(code))
				{
					code.opcode = with.opcode;
					code.operand = with.operand;
					swapped++;
				}
				yield return code;
			}
			if (swapped != 1)
				Log.Error($"[Harmony3StrictCompat] Satellite Minimap: expected one {what}, replaced {swapped}");
		}

		// UIR Notifications "days of food" row: FoodReadout.Read re-counts every real second and rebuilds the hover card's
		// text, so its card restarts each second and can only be read while paused. Re-count every 5 s, and not at all
		// while the row is hovered (hover seen this frame or the last), so the card holds still until the mouse leaves.
		static FieldInfo uirFoodNextRead, uirFoodShowsField;
		static int uirFoodHoverFrame = -10;
		static void UirFoodNoteHover(Rect row)
		{
			if (Mouse.IsOver(row)) uirFoodHoverFrame = Time.frameCount;
		}
		static bool UirFoodHoldWhileHovered(out float __state)
		{
			__state = (float)uirFoodNextRead.GetValue(null);
			return !(Time.frameCount - uirFoodHoverFrame <= 1 && (bool)uirFoodShowsField.GetValue(null));
		}
		static void UirFoodReadEvery5s(float __state)
		{
			if ((float)uirFoodNextRead.GetValue(null) != __state)
				uirFoodNextRead.SetValue(null, Time.realtimeSinceStartup + 5f);
		}

		// UIR Colonist Card info rows: the meal "Ingredients" line ends with " (* only stacks with similar meals)", which
		// takes a third of the row. The row shows the line without that note; its tooltip shows the whole line.
		// The rows are drawn outside the inspect window's own pass, so Mouse.IsOver (and with it UIR's CoreWidgets.Tip)
		// says "blocked" for them: no row hover, no tooltip. In DrawRow the mouse test is the plain rect test, and the
		// tooltip is entered straight into TooltipHandler's active tips (what TipRegion does once IsOver passes); UIR Core
		// draws it as its hover card. Since UIR's 2026-11-18 build DrawRow only tips rows it had to truncate.
		static readonly Dictionary<string, string> uirInfoFullLines = [];
		static readonly AccessTools.FieldRef<Dictionary<int, ActiveTip>> tipActive = AccessTools.StaticFieldRefAccess<Dictionary<int, ActiveTip>>(AccessTools.Field(typeof(TooltipHandler), "activeTips"));
		static readonly AccessTools.FieldRef<int> tipFrame = AccessTools.StaticFieldRefAccess<int>(AccessTools.Field(typeof(TooltipHandler), "frame"));
		static string uirStackNote;
		static void UirInfoStripStackNote(ref string str)
		{
			if (str == null) return;
			uirStackNote ??= " (* " + "OnlyStacksWithCompatibleMeals".Translate().Resolve() + ")";
			if (!str.Contains(uirStackNote)) return;
			if (uirInfoFullLines.Count > 200) uirInfoFullLines.Clear();
			foreach (var line in str.Split('\n'))
				if (line.Contains(uirStackNote))
					uirInfoFullLines[line.Replace(uirStackNote, "").TrimEnd('\r')] = line.TrimEnd('\r');
			str = str.Replace(uirStackNote, "");
		}

		static bool UirInfoRowMouseIn(Rect rect) => rect.Contains(Event.current.mousePosition);

		// UIR's row tip: title is the row key (text before ": "), body the value; only called for truncated rows
		static void UirInfoRowCardTip(Rect rect, string title, string body, string key, Color? accent)
		{
			string line = title == null ? body : title + ": " + body;
			if (line != null) UirInfoRowTip(rect, new TipSignal(line));
		}

		static void UirInfoRowTip(Rect rect, TipSignal tip)
		{
			if (Event.current.type != EventType.Repaint || tip.text == null || !rect.Contains(Event.current.mousePosition)) return;
			string text = uirInfoFullLines.TryGetValue(tip.text, out var full) ? full : tip.text;
			var tips = tipActive();
			if (!tips.TryGetValue(tip.uniqueId, out var active))
			{
				tips[tip.uniqueId] = active = new ActiveTip(tip);
				active.firstTriggerTime = Time.realtimeSinceStartup;
			}
			active.lastTriggerFrame = tipFrame();
			active.signal.text = text;
		}

		static IEnumerable<CodeInstruction> UirInfoRowHoverCard(IEnumerable<CodeInstruction> instructions)
		{
			var tipRegion = AccessTools.Method("UIRethemed.Core.CoreWidgets:Tip", [typeof(Rect), typeof(string), typeof(string), typeof(string), typeof(Color?)]);
			var isOver = AccessTools.Method(typeof(Mouse), nameof(Mouse.IsOver), [typeof(Rect)]);
			int tips = 0, overs = 0;
			foreach (var code in instructions)
			{
				if (code.Calls(tipRegion))
				{
					code.operand = AccessTools.Method(typeof(Harmony3StrictCompatMod), nameof(UirInfoRowCardTip));
					tips++;
				}
				else if (code.Calls(isOver))
				{
					code.operand = AccessTools.Method(typeof(Harmony3StrictCompatMod), nameof(UirInfoRowMouseIn));
					overs++;
				}
				yield return code;
			}
			if (tips != 1 || overs == 0)
				Log.Error($"[Harmony3StrictCompat] UIR Colonist Card info row: expected one CoreWidgets.Tip and some Mouse.IsOver calls, replaced {tips} and {overs}");
		}
		// Styles are built on first draw (main thread, defs loaded): UIR's NotificationStyles.Resolve touches its texture
		// fields and NotificationColorDefOf, and from the mod constructor that runs UIR's texture loading off the main
		// thread (and sees null DefOfs).
		static MethodInfo uirResolveCall;
		static object[] uirMessageStyles;
		static readonly Color?[] uirMessageAccents = new Color?[4];
		static Action<Rect, string, string, string, Color?> uirHoverRegion;
		static MethodInfo uirPlacedDraw;
		static Func<string, string, Vector2> uirPlacedSizeCall;
		static Func<Rect, float, float, float> uirBesideCall;
		const string UirAlertsPart = "Notifications alerts";   // UIR's own Failsafe part name for its alert hover cards
		const int UirMessageCardWindow = 0x5A1722;
		static Dictionary<MessageTypeDef, string> uirMessageHeaders;

		static string UirHeaderOf(MessageTypeDef def)
		{
			if (uirMessageHeaders == null)
			{
				uirMessageHeaders = new Dictionary<MessageTypeDef, string>();
				void Name(string header, params MessageTypeDef[] defs) { foreach (var d in defs) if (d != null) uirMessageHeaders[d] = header; }
				Name("Major threat", MessageTypeDefOf.ThreatBig);
				Name("Threat", MessageTypeDefOf.ThreatSmall);
				Name("Death", MessageTypeDefOf.PawnDeath);
				Name("Health", MessageTypeDefOf.NegativeHealthEvent);
				Name("Setback", MessageTypeDefOf.NegativeEvent);
				Name("Notice", MessageTypeDefOf.NeutralEvent, MessageTypeDefOf.SilentInput);
				Name("Task completed", MessageTypeDefOf.TaskCompletion);
				Name("Good news", MessageTypeDefOf.PositiveEvent);
				Name("Resolved", MessageTypeDefOf.SituationResolved);
				Name("Not possible", MessageTypeDefOf.RejectInput);
				Name("Caution", MessageTypeDefOf.CautionInput);
			}
			return def != null && uirMessageHeaders.TryGetValue(def, out var h) ? h : "Message";
		}
		static Dictionary<MessageTypeDef, int> uirMessageKinds;
		static readonly AccessTools.FieldRef<List<Message>> liveMessages = AccessTools.StaticFieldRefAccess<List<Message>>(AccessTools.Field(typeof(Messages), "liveMessages"));
		static readonly AccessTools.FieldRef<Message, float> messageStart = AccessTools.FieldRefAccess<Message, float>("startingTime");
		static readonly AccessTools.FieldRef<Message, float> messageFlash = AccessTools.FieldRefAccess<Message, float>("flashTime");
		static readonly AccessTools.FieldRef<Message, int> messageId = AccessTools.FieldRefAccess<Message, int>("ID");

		static int UirKindOf(MessageTypeDef def)
		{
			if (uirMessageKinds == null)
			{
				uirMessageKinds = new Dictionary<MessageTypeDef, int>();
				void Kind(int kind, params MessageTypeDef[] defs) { foreach (var d in defs) if (d != null) uirMessageKinds[d] = kind; }
				Kind(3, MessageTypeDefOf.ThreatBig, MessageTypeDefOf.PawnDeath);
				Kind(2, MessageTypeDefOf.ThreatSmall, MessageTypeDefOf.NegativeEvent, MessageTypeDefOf.NegativeHealthEvent, MessageTypeDefOf.CautionInput, MessageTypeDefOf.RejectInput);
				Kind(1, MessageTypeDefOf.PositiveEvent, MessageTypeDefOf.TaskCompletion, MessageTypeDefOf.SituationResolved);
			}
			return def != null && uirMessageKinds.TryGetValue(def, out var k) ? k : 0;
		}

		// Messages roll-up: UIR's column has folding section headings (Letters, Alerts, Events) drawn by
		// SectionHeading.Draw, which takes the HudSection enum and keeps the folded state by the enum's name in
		// UIR's settings. The message rows get a heading of their own by passing the unused value 3; NameOf/IconOf
		// prefixes give that value the name "Messages" and Phosphor's list icon. Folding hides the rows (messages
		// still expire). Off when UIR's "section headings" setting is off, or if UIR ever defines a 4th section.
		const int UirMessagesSectionValue = 3;
		static object uirMessagesSection;
		static MethodInfo uirHeadingShows, uirHeadingFolded, uirHeadingDraw, uirHeadingWidth;
		static Func<float> uirColumnShared;
		static readonly object[] uirMessageColorDefs = new object[4];

		static void UirMessagesSectionSetup(Harmony harmony)
		{
			var sectionType = AccessTools.TypeByName("UIRethemed.Notifications.HudSection");
			var shows = Target("UIRethemed.Notifications.SectionHeading:Shows");
			var folded = Target("UIRethemed.Notifications.SectionHeading:Folded");
			var draw = Target("UIRethemed.Notifications.SectionHeading:Draw");
			var widthFor = Target("UIRethemed.Notifications.SectionHeading:WidthFor");
			var nameOf = Target("UIRethemed.Notifications.SectionHeading:NameOf");
			var iconOf = Target("UIRethemed.Notifications.SectionHeading:IconOf");
			var shared = Target("UIRethemed.Notifications.HudColumn:get_Shared");
			var unseen = Target("UIRethemed.Notifications.SectionHeading:Unseen");
			var see = Target("UIRethemed.Notifications.SectionHeading:See");
			var widestName = Target("UIRethemed.Notifications.SectionHeading:get_WidestName");
			if (sectionType == null || shows == null || folded == null || draw == null || widthFor == null || nameOf == null || iconOf == null || shared == null
				|| unseen == null || see == null || widestName == null)
				return;
			if (Enum.IsDefined(sectionType, UirMessagesSectionValue))
			{
				Log.Error($"[Harmony3StrictCompat] UI Rethemed - Notifications now defines HudSection {Enum.ToObject(sectionType, UirMessagesSectionValue)}: Messages roll-up off, redo it");
				return;
			}
			uirMessagesSection = Enum.ToObject(sectionType, UirMessagesSectionValue);
			uirHeadingShows = shows; uirHeadingFolded = folded; uirHeadingDraw = draw; uirHeadingWidth = widthFor;
			uirColumnShared = (Func<float>)shared.CreateDelegate(typeof(Func<float>));
			harmony.Patch(shared, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirSharedWithMessages)));
			harmony.Patch(nameOf, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirMessagesSectionName)));
			harmony.Patch(iconOf, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirMessagesSectionIcon)));
			harmony.Patch(unseen, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirMessagesSectionUnseen)));
			harmony.Patch(see, prefix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirMessagesSectionSee)));
			harmony.Patch(widestName, postfix: new HarmonyMethod(typeof(Harmony3StrictCompatMod), nameof(UirWidestWithMessages)));
		}

		// Heading width (Static: every heading's width; Dynamic: the column width a heading asks for) is sized for the
		// widest name among UIR's own sections, so "Messages" got cut to "Mess...". Count it too, measured as UIR's
		// NotificationsWidgets.Width does (Small font).
		static void UirWidestWithMessages(ref float __result)
		{
			var font = Text.Font;
			Text.Font = GameFont.Small;
			__result = Mathf.Max(__result, Mathf.Ceil(Text.CalcSize("Messages").x));
			Text.Font = font;
		}

		// UIR (2026-11-13) counts items that arrived while a section was folded, in arrays sized to its 3 sections and
		// indexed by the section value, so value 3 would throw. The Messages heading opts out: no "new" count or glow.
		// ponytail: messages expire in 30 s anyway; give it its own seen set if the glow is wanted while folded.
		static bool UirMessagesSectionUnseen(object section, ref int __result)
		{
			if (Convert.ToInt32(section) != UirMessagesSectionValue) return true;
			__result = 0;
			return false;
		}

		static bool UirMessagesSectionSee(object section) => Convert.ToInt32(section) != UirMessagesSectionValue;

		// Messages' wanted column width from the last draw (0 when none show). UIR's sections read the shared width
		// before drawing, so they follow the messages one frame later.
		static float uirMessagesWanted;

		static void UirSharedWithMessages(ref float __result)
		{
			if (uirMessagesWanted > __result) __result = uirMessagesWanted;
		}

		static bool UirMessagesSectionName(object section, ref string __result)
		{
			if (Convert.ToInt32(section) != UirMessagesSectionValue) return true;
			__result = "Messages";
			return false;
		}

		static Texture2D uirMessagesIcon;

		static bool UirMessagesSectionIcon(object section, ref Texture2D __result)
		{
			if (Convert.ToInt32(section) != UirMessagesSectionValue) return true;
			__result = uirMessagesIcon ??= ContentFinder<Texture2D>.Get("UIRethemedCore/Phosphor/list");
			return false;
		}

		static object[] UirStyles()
		{
			if (uirMessageStyles != null) return uirMessageStyles;
			// Kinds 0-3 are UIR's NotificationKind (Neutral, Good, Warning, Bad); Resolve(kind) with no extensions is its
			// plain style for that kind. Accent is the colour after the user's theme override.
			var styles = new object[4];
			var kindType = uirResolveCall.GetParameters()[0].ParameterType;
			for (int kind = 0; kind < 4; kind++)
			{
				var style = uirResolveCall.Invoke(null, new object[] { Enum.ToObject(kindType, kind), null, null, null });
				styles[kind] = style;
				var colorDef = AccessTools.Field(style.GetType(), "color").GetValue(style);
				uirMessageColorDefs[kind] = colorDef;
				uirMessageAccents[kind] = colorDef == null ? null : (Color?)AccessTools.PropertyGetter(colorDef.GetType(), "Accent").Invoke(colorDef, null);
			}
			return uirMessageStyles = styles;
		}

		static bool UirMessagesInStack()
		{
			int position = (int)uirPositionCall.Invoke(null, null);
			bool hanging = position == uirMiddleRight || position == uirTopRight;
			if (Current.ProgramState != ProgramState.Playing || Find.LetterStack == null || Find.Alerts == null
				|| (position != uirBottomRight && !hanging))
			{
				uirMessagesWanted = 0f;
				return true;
			}
			var messages = liveMessages();
			if (messages.Count == 0)
			{
				uirMessagesWanted = 0f;
				return false;
			}
			var styles = UirStyles();
			bool heading = uirMessagesSection != null && (bool)uirHeadingShows.Invoke(null, new object[] { uirMessagesSection, messages.Count });
			bool folded = heading && (bool)uirHeadingFolded.Invoke(null, new object[] { uirMessagesSection });
			// Width as UIR's sections work it out (rows 154-320 px each, heading's own width), reported to its shared
			// column through the HudColumn.Shared postfix, so every section and the messages share one width.
			float wanted = 0f;
			foreach (var msg in messages) wanted = Mathf.Max(wanted, uirRowWidthCall(msg.text));
			if (heading) wanted = Mathf.Max(wanted, (float)uirHeadingWidth.Invoke(null, new object[] { uirMessagesSection, messages.Count }));
			uirMessagesWanted = wanted;
			float width = uirColumnShared != null ? uirColumnShared() : wanted;
			float x = uirColumnXCall(width);
			// Slots top-down: heading, then rows. Bottom-right: the block ends above the alerts, newest row lowest.
			// Middle-right and top-right: LastTopY is the alerts' bottom (UIR's EndLetters), the block hangs below, newest row highest.
			int slots = (heading ? 1 : 0) + (folded ? 0 : messages.Count);
			float y = hanging ? Find.LetterStack.LastTopY + UirStackGap
				: Find.LetterStack.LastTopY - Find.Alerts.AlertsHeight - UirStackGap - (slots - 1) * UirRowStep - UirRowHeight;
			if (heading)
			{
				// Its colour is the most pressing message (bad, then warning).
				int pressing = -1;
				foreach (var msg in messages)
				{
					int kind = UirKindOf(msg.def);
					if ((kind == 3 || kind == 2) && kind > pressing) pressing = kind;
				}
				uirHeadingDraw.Invoke(null, new object[] { new Rect(x, Mathf.Round(y), width, UirRowHeight),
					uirMessagesSection, messages.Count, pressing < 0 ? null : uirMessageColorDefs[pressing], float.MaxValue,
					(Func<string>)(() => string.Join("\n", messages.Select(m => m.text).Reverse())), (Func<IEnumerable<object>>)(() => messages), 0, null });
				y += UirRowStep;
			}
			if (folded) return false;
			for (int j = 0; j < messages.Count; j++, y += UirRowStep)
			{
				var msg = messages[hanging ? messages.Count - 1 - j : j];
				var rect = new Rect(x, Mathf.Round(y), width, UirRowHeight);
				msg.lastDrawRect = rect;
				bool over = Mouse.IsOver(rect);
				float hover = uirHoverCall(rect, Gen.HashCombineInt(messageId(msg), 0x5A17), over);
				if (messageFlash(msg) + 0.6f > RealTime.LastRealTime) hover = 1f;
				var target = msg.lookTargets != null ? msg.lookTargets.TryGetPrimaryTarget() : GlobalTargetInfo.Invalid;
				bool canJump = CameraJumper.CanJump(target), hasQuest = msg.quest != null && !msg.quest.hidden;
				if (Event.current.type == EventType.Repaint)
				{
					uirRowDrawCall.Invoke(null, new object[] { rect, styles[UirKindOf(msg.def)], msg.text, hover, default(Color), -1f, false });
					if (canJump || hasQuest) UIHighlighter.HighlightOpportunity(rect, "Messages");
				}
				if (over)
				{
					msg.ResetTimer();
					Messages.Notify_Mouseover(msg);
					if (uirPlacedDraw != null)
					{
						if (Event.current.type == EventType.Repaint)
						{
							string header = UirHeaderOf(msg.def);
							var size = uirPlacedSizeCall(header, msg.text);
							float cardX = uirBesideCall(new Rect(x, 0f, width, 0f), size.x, 8f);
							float cardY = Mathf.Round(Mathf.Clamp(Event.current.mousePosition.y, 0f, Mathf.Max(0f, UI.screenHeight - size.y)));
							uirPlacedDraw.Invoke(null, new object[] { UirMessageCardWindow, new Vector2(cardX, cardY), header, msg.text,
								uirMessageAccents[UirKindOf(msg.def)], UirAlertsPart });
						}
					}
					else if (uirHoverRegion != null) uirHoverRegion(rect, UirHeaderOf(msg.def), msg.text, null, uirMessageAccents[UirKindOf(msg.def)]);
					else
					{
						Text.Font = GameFont.Small;
						if (Text.CalcSize(msg.text).x > width - 38f) TooltipHandler.TipRegion(rect, msg.text);
					}
				}
				if (!Widgets.ButtonInvisible(rect)) continue;
				if (Event.current.button == 1)
				{
					messageStart(msg) = -99999f;
					Verse.Sound.SoundStarter.PlayOneShotOnCamera(SoundDefOf.Click);   // what UIR's LetterCards.DrawButtonAt plays
				}
				else if (canJump)
				{
					CameraJumper.TryJumpAndSelect(target);
					PlayerKnowledgeDatabase.KnowledgeDemonstrated(ConceptDefOf.ClickingMessages, KnowledgeAmount.Total);
				}
				else if (hasQuest)
				{
					if (Find.MainTabsRoot.OpenTab == MainButtonDefOf.Quests) Verse.Sound.SoundStarter.PlayOneShotOnCamera(SoundDefOf.Click);
					else Find.MainTabsRoot.SetCurrentTab(MainButtonDefOf.Quests);
					((MainTabWindow_Quests)MainButtonDefOf.Quests.TabWindow).Select(msg.quest);
				}
			}
			return false;
		}

		static void UirLongerMessages(ref float __result) => __result += UirMessageExtraLife;

		// ---- Flourish - Everyday Animations: telescope drawn under the posed pawn, not between body and hands ----
		// A building always draws below pawns, so in the anchored telescope pose the pawn's body covers the telescope
		// and the hands hold nothing visible. Flourish draws the hands from a postfix on
		// PawnRenderUtility.DrawEquipmentAndApparelExtras, whose drawPos is the body at pawn layer 90 (above every
		// body/head/apparel node), at +0.001..0.0015. While the anchored pose is running (pose reached, not the walk
		// there), draw the pose target's graphic again at +0.0005: over the pawn, under the hands. Mesh and material
		// only, so the building's shadow is not repeated on top of the pawn. The real building still draws below.
		static FieldInfo flPddDef, flPddTimelineStart, flDefWorkerClass;
		static Type flAnchoredWorker;
		static Func<Pawn, object> flDataForCall;

		static void FlDrawAnchorTargetOverPawn(Pawn pawn, Vector3 drawPos, Rot4 facing, PawnRenderFlags flags)
		{
			if (pawn == null || !facing.IsHorizontal || (flags & (PawnRenderFlags.Portrait | PawnRenderFlags.Cache | PawnRenderFlags.Invisible | PawnRenderFlags.Statue)) != 0) return;
			var thing = pawn.CurJob?.targetA.Thing;
			if (thing == null || !thing.Spawned || thing.Map != pawn.Map || pawn.pather?.Moving == true) return;
			var data = flDataForCall(pawn);
			if (data == null || (int)flPddTimelineStart.GetValue(data) == int.MinValue) return;
			var def = flPddDef.GetValue(data);
			if (def == null || !flAnchoredWorker.IsAssignableFrom(flDefWorkerClass.GetValue(def) as Type)) return;
			var graphic = thing.Graphic;
			if (graphic == null) return;
			var rot = thing.Rotation;
			var loc = thing.DrawPos + graphic.DrawOffset(rot);
			loc.y = drawPos.y + 0.0005f;
			GenDraw.DrawMeshNowOrLater(graphic.MeshAt(rot), loc, graphic.QuatFromRot(rot), graphic.MatAt(rot, thing), drawNow: false);
		}

		// ---- Flourish - Everyday Animations: anchored pose ignores the target's mirrored art ---------------------
		// JobAnimationWorker_Anchored (only Flourish_Watch_Telescope uses it) draws the pawn at the target's
		// TrueCenter + def.anchor, facing def.anchorFacing, both fixed world values. The vanilla telescope is
		// Graphic_Single with drawRotated false, so vanilla mirrors its art when it is rotated West (Graphic.WestFlipped)
		// and the eyepiece swaps sides. Flourish's values fit the unmirrored art (pawn east of it, facing West, on the
		// interaction-cell side); when the target is drawn mirrored, Evaluate's reads of def.anchor.x and
		// def.anchorFacing get the mirror image (x negated, East <-> West).
		// The body/hand tracks are facing-relative, so they follow. Swaps the reads instead of writing the shared def,
		// because pawn rendering can run on several threads.
		static FieldInfo flAnchor, flAnchorFacing;

		static IEnumerable<CodeInstruction> FlMirrorAnchorTranspiler(IEnumerable<CodeInstruction> instructions)
		{
			var codes = instructions.ToList();
			var x = AccessTools.Field(typeof(Vector2), nameof(Vector2.x));
			var y = AccessTools.Field(typeof(Vector2), nameof(Vector2.y));
			int anchors = 0, facings = 0;
			for (int i = 0; i < codes.Count; i++)
			{
				if (codes[i].opcode == OpCodes.Ldflda && Equals(codes[i].operand, flAnchor) && i + 1 < codes.Count
					&& codes[i + 1].opcode == OpCodes.Ldfld && (Equals(codes[i + 1].operand, x) || Equals(codes[i + 1].operand, y)))
				{
					// stack: def -> def, pawn -> float
					var getter = Equals(codes[i + 1].operand, x) ? nameof(FlAnchorX) : nameof(FlAnchorY);
					codes[i] = new CodeInstruction(OpCodes.Ldarg_1).MoveLabelsFrom(codes[i]);
					codes[i + 1] = new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Harmony3StrictCompatMod), getter)).MoveLabelsFrom(codes[i + 1]);
					anchors++;
				}
				else if (codes[i].opcode == OpCodes.Ldfld && Equals(codes[i].operand, flAnchorFacing))
				{
					codes[i] = new CodeInstruction(OpCodes.Ldarg_1).MoveLabelsFrom(codes[i]);
					codes.Insert(i + 1, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Harmony3StrictCompatMod), nameof(FlAnchorFacing))));
					facings++;
				}
			}
			if (anchors != 2 || facings != 2)
			{
				Log.Error($"[Harmony3StrictCompat] Flourish anchored pose: expected 2 anchor and 2 facing reads, found {anchors}/{facings}; telescope pose left unmirrored");
				return instructions;
			}
			return codes;
		}

		static bool FlTargetMirrored(Pawn pawn)
		{
			var thing = pawn?.CurJob?.targetA.Thing;
			if (thing == null) return false;
			var rot = thing.Rotation;
			var graphic = thing.Graphic;
			return graphic != null && ((rot == Rot4.West && graphic.WestFlipped) || (rot == Rot4.East && graphic.EastFlipped));
		}

		static float FlAnchorX(object def, Pawn pawn)
		{
			float ax = ((Vector2)flAnchor.GetValue(def)).x;
			return FlTargetMirrored(pawn) ? -ax : ax;
		}

		static float FlAnchorY(object def, Pawn pawn) => ((Vector2)flAnchor.GetValue(def)).y;

		static Rot4 FlAnchorFacing(object def, Pawn pawn)
		{
			var facing = (Rot4)flAnchorFacing.GetValue(def);
			return FlTargetMirrored(pawn) && facing.IsHorizontal ? facing.Opposite : facing;
		}

		// ---- VSIE "cured my <relation>" thought shows an unresolved label --------------------------------------
		// ThoughtWorker_CuredMyFriend grants the thought when the patient is a relative by pawn.GetRelations, which
		// includes implied relations (sibling, cousin, grandparent...). Thought_CuredMyFriend.LabelCap only searches
		// DirectRelations, so for those it falls back to base.LabelCap: the raw "{SECONDPAWN_nameDef} cured my {0}"
		// template, a "Could not resolve symbol" error, and UI Rethemed then drops to the vanilla Social tab. It also
		// genders the relation word by the observer instead of the patient. Same tale lookup, vanilla relation pick.
		static Type vsieTaleType;
		static FieldInfo vsieFirst, vsieSecond, vsieThird;
		static Func<Pawn, Tale, bool> vsieHaveNoticed;

		static bool VsieCuredMyFriendLabel(Thought_SituationalSocial __instance, ref string __result)
		{
			Pawn pawn = __instance.pawn, other = __instance.otherPawn, second = null, third = null;
			Tale latest = null;
			foreach (var tale in Find.TaleManager.AllTalesListForReading)
			{
				if (tale.def != __instance.def.taleDef || !vsieTaleType.IsInstanceOfType(tale) || !vsieHaveNoticed(pawn, tale)) continue;
				if ((vsieFirst.GetValue(tale) as TaleData_Pawn)?.pawn != pawn) continue;
				var s = (vsieSecond.GetValue(tale) as TaleData_Pawn)?.pawn;
				if (s != other || (latest != null && tale.AgeTicks >= latest.AgeTicks)) continue;
				latest = tale; second = s; third = (vsieThird.GetValue(tale) as TaleData_Pawn)?.pawn;
			}
			if (third == null) return true;
			string relation = pawn.GetMostImportantRelation(third)?.GetGenderSpecificLabel(third) ?? "friend";
			__result = __instance.CurStage.label.Formatted(relation, second.Named("SECONDPAWN"), third.Named("THIRDPAWN"), pawn.Named("PAWN"));
			return false;
		}

		// ---- UI Rethemed hover card: long rows with a value overlap the next row ---------------------------------
		// HoverCard.DrawGroup draws a row with a value through Theme.StatLine: label and value share one 22 px rect
		// and LineHeight reserves a fixed 24, so a long label (VSIE's opinion thoughts are full sentences) wraps over
		// the row below and over its own value. Rows that fit keep UIR's own drawing. A row that does not fit gets its
		// label wrapped beside the value and a taller row. StatLine has other callers with fixed layouts, so only
		// calls made from DrawGroup change.
		static MethodInfo hcGroupBodyWidth; // private static float GroupBodyWidth(Card)
		static Action<Rect, string, TextAnchor, Color, GameFont> hcThemeLabel; // Theme.Label: theme fade (card appear) and colours
		static Func<Color> hcTextBright;
		static Func<Rect, float, Rect?, bool> hcHoverGlow; // Theme.HoverGlow: the row glow StatLine draws under every row
		static FieldInfo hcLabel, hcValue, hcIcon, hcBar, hcAccent;
		static bool hcInGroup;

		// UIR's Gear tab measures the vacuum gauge's label and value widths with whatever Text.Font the last drawer left
		// (its other gauges and the comfy-temperature texts force Small first), then draws them in Small. Measured in
		// Tiny, the label truncates to "Vacuum resist..." and "92%" to "9...", and the bar rect changes width, which
		// restarts its fill animation; the next 0.5 s rebuild may land on Small again, hence the flicker.
		static void UirVacuumFontEnter(out GameFont __state)
		{
			__state = Text.Font;
			Text.Font = GameFont.Small;
		}
		// Personal tweak on top: the stat's own "Vacuum resistance" label leaves the bar a few pixels wide, so the
		// gauge is relabelled "Vacuum res." and its label width remeasured (still in Small here).
		static void UirVacuumFontExit(GameFont __state)
		{
			if (uirGaugeLabel != null && uirVacuumGauge.GetValue(null) is { } gauge)
			{
				uirGaugeLabel.SetValue(gauge, "Vacuum res.");
				uirVacuumLabelWidth.SetValue(null, Text.CalcSize("Vacuum res.").x + 2f);
			}
			Text.Font = __state;
		}
		static FieldInfo uirVacuumGauge, uirVacuumLabelWidth, uirGaugeLabel;

		// Personal tweak: the Alt cell inspector is 336 wide with a 170 value column, so "Unbelievably impressive (170.3)"
		// is cut to "Unbelievably impressiv..." and the room stat numbers never show. The widths are inlined consts:
		// window/divider 336, row 312, value column and Truncate 170. Each gets + cellInspectorExtra in every method
		// that draws the window. The extra follows the content, the way vanilla sizes the height from last frame's
		// numLines: DrawRow and DrawHeader measure their text while drawing, and OnGUI turns the widest overflow of the
		// last fill into the next window's extra (0 when everything fits). Other mods' rows (Geological Landforms) go
		// through DrawRow and count too.
		const float CellInspectorMaxExtra = 300f; // never wider than 336 + this
		static float cellInspectorExtra, cellInspectorNeed = -1f; // -1: no fill since the last OnGUI, keep the old width

		static IEnumerable<CodeInstruction> WiderCellInspector(IEnumerable<CodeInstruction> instructions)
		{
			var extra = AccessTools.Field(typeof(Harmony3StrictCompatMod), nameof(cellInspectorExtra));
			foreach (var c in instructions)
			{
				yield return c;
				if (c.opcode == OpCodes.Ldc_R4 && c.operand is float f && (f == 336f || f == 312f || f == 170f))
				{
					yield return new CodeInstruction(OpCodes.Ldsfld, extra);
					yield return new CodeInstruction(OpCodes.Add);
				}
			}
		}

		static void CellInspectorResize()
		{
			if (cellInspectorNeed < 0f) return;
			cellInspectorExtra = Mathf.Min(Mathf.Ceil(cellInspectorNeed), CellInspectorMaxExtra);
			cellInspectorNeed = -1f;
		}

		// value column is 170 wide; LabelEllipses (Text.ClampTextWithEllipsis) cuts text wider than the column - 13
		static void CellInspectorMeasureRow(string info) =>
			cellInspectorNeed = Mathf.Max(cellInspectorNeed, Mathf.Max(0f, info.NullOrEmpty() ? 0f : Text.CalcSize(info).x + 14f - 170f));

		// heading (room role) is drawn centred in Medium font across the 312 row
		static void CellInspectorMeasureHeader(string text)
		{
			if (text.NullOrEmpty()) return;
			var font = Text.Font;
			Text.Font = GameFont.Medium;
			cellInspectorNeed = Mathf.Max(cellInspectorNeed, Mathf.Max(0f, Text.CalcSize(text).x + 8f - 312f));
			Text.Font = font;
		}

		// VEF ThingWithFloorGraphic (VFE Pirates warcasket weapons): on the map the thing shows the graphic of its
		// FloorGraphicExtension (the boxed weapon, drawSize 1), but Widgets.GetIconFor takes the icon scale from
		// GenUI.IconDrawScale(def), i.e. the weapon's own graphicData.drawSize (1.7). The box icon is drawn 1.7x and
		// spills out of its slot in the info card, inspect pane and storage tab. While the floor graphic is the icon,
		// the scale comes from the floor graphic's drawSize. Per def: 0 = no floor graphic.
		static FieldInfo floorGraphicData;
		static readonly Dictionary<ThingDef, float> floorIconScale = new();

		static void FloorGraphicIconScale(Thing thing, ref float scale)
		{
			// same test as ThingWithFloorGraphic.Graphic; a minified or carried thing has another holder
			if (thing?.ParentHolder is not Map ||!thing.def.uiIconPath.NullOrEmpty() || thing.UIIconOverride != null || thing.StyleDef?.UIIcon != null)
				return;
			var def = thing.def;
			if (!floorIconScale.TryGetValue(def, out float floorScale))
			{
				var extension = def.modExtensions?.Find(e => e.GetType() == floorGraphicData.DeclaringType);
				floorScale = extension != null && floorGraphicData.GetValue(extension) is GraphicData floor
					? def.uiIconScale * Mathf.Min(floor.drawSize.x / def.Size.x, floor.drawSize.y / def.Size.z) : 0f;
				floorIconScale[def] = floorScale;
			}
			if (floorScale > 0f)
				scale = floorScale;
		}

		// Personal tweak: the Compare gear window marks its two sides with the theme's blue (equipped) and yellow
		// (comparing): bars, slot frames, the "Equipped · Legendary" subtitle and the values. That blue is exactly UIR's
		// Excellent quality colour and the yellow is close to Legendary, so "Equipped · Legendary" reads as an Excellent
		// item and the other way round. The sides get teal and pink, hues no quality uses (red, brown, green, blue,
		// purple, orange). Swaps the HeldColor/OtherColor and Theme.TextBlue/TextYellow reads in Contents and Row.
		static readonly Color UirCompareHeld = new(0.21f, 0.77f, 0.75f), UirCompareOther = new(0.85f, 0.29f, 0.57f);
		static readonly Color UirCompareHeldText = new(0.60f, 0.91f, 0.89f), UirCompareOtherText = new(0.95f, 0.63f, 0.78f);
		static Color UirCompareHeldColor() => UirCompareHeld;
		static Color UirCompareOtherColor() => UirCompareOther;
		static Color UirCompareHeldTextColor() => UirCompareHeldText;
		static Color UirCompareOtherTextColor() => UirCompareOtherText;

		static IEnumerable<CodeInstruction> UirCompareSideColors(IEnumerable<CodeInstruction> instructions)
		{
			var swap = new Dictionary<string, string>
			{
				["get_HeldColor"] = nameof(UirCompareHeldColor),
				["get_OtherColor"] = nameof(UirCompareOtherColor),
				["get_TextBlue"] = nameof(UirCompareHeldTextColor),
				["get_TextYellow"] = nameof(UirCompareOtherTextColor),
			};
			int swapped = 0;
			foreach (var c in instructions)
			{
				if (c.opcode == OpCodes.Call && c.operand is MethodInfo m && swap.TryGetValue(m.Name, out var to)
					&& (m.DeclaringType.Name == "GearCompareWindow" || m.DeclaringType.FullName == "UIRethemed.Core.Theme"))
				{
					c.operand = AccessTools.Method(typeof(Harmony3StrictCompatMod), to);
					swapped++;
				}
				yield return c;
			}
			if (swapped == 0)
				Log.Error("[Harmony3StrictCompat] UI Rethemed GearCompareWindow shape changed, compare side colours not applied");
		}

		// Personal tweak: the Gear tab overview draws its cards as loadout, mass, stock-up, comfy temperature, combat.
		// Wanted: mass, combat, temperature, stock-up. The stock-up loop and the temperature card are inline, so the
		// `DrawGaugeCard(ref y, width)` call (ldloca y; ldloc width; call) is cut from the end and dropped in front of the
		// stock-up loop's init (`ldc.i4.0; stloc i; br COND`, COND found from `ldsfld stocks; callvirt get_Count`), and
		// the stock-up loop is cut from there and appended where the combat call was. Labels stay on the new first
		// instruction of each spot. Untouched when either shape is missing.
		static IEnumerable<CodeInstruction> UirStatsPanelOrder(IEnumerable<CodeInstruction> instructions)
		{
			var codes = instructions.ToList();
			var gearTab = AccessTools.TypeByName("UIRethemed.InspectorTabs.GearTab");
			var gauge = AccessTools.DeclaredMethod(gearTab, "DrawGaugeCard");
			var stocks = AccessTools.DeclaredField(gearTab, "stocks");
			int call = codes.FindIndex(c => c.Calls(gauge));
			int count = codes.FindIndex(c => c.opcode == OpCodes.Ldsfld && c.operand is FieldInfo f && f == stocks
				&& codes[codes.IndexOf(c) + 1].opcode == OpCodes.Callvirt && ((MethodInfo)codes[codes.IndexOf(c) + 1].operand).Name == "get_Count");
			if (call < 2 || count < 1 || codes[call - 2].opcode != OpCodes.Ldloca_S || !codes[call - 1].IsLdloc())
			{
				Log.Error("[Harmony3StrictCompat] UIR DrawStatsPanel shape changed, card order left as shipped");
				return codes;
			}
			// loop condition starts one before `ldsfld stocks` (ldloc i) and carries the label the init's br jumps to
			int cond = count - 1;
			var condLabels = codes[cond].labels;
			int br = codes.FindIndex(c => (c.opcode == OpCodes.Br || c.opcode == OpCodes.Br_S) && c.operand is Label l && condLabels.Contains(l));
			// loop ends at the blt after get_Count (+1 for the callvirt, +1 for blt)
			int loopEnd = count + 2;
			if (condLabels.Count == 0 || br < 2 || br > cond || !(codes[loopEnd].opcode == OpCodes.Blt || codes[loopEnd].opcode == OpCodes.Blt_S) || loopEnd >= call - 2)
			{
				Log.Error("[Harmony3StrictCompat] UIR DrawStatsPanel stock loop shape changed, card order left as shipped");
				return codes;
			}
			int loopStart = br - 2; // ldc.i4.0; stloc i; br COND
			var gaugeCall = codes.GetRange(call - 2, 3);
			var loop = codes.GetRange(loopStart, loopEnd + 1 - loopStart);
			var afterCall = codes[call + 1];
			// labels: whatever pointed at the loop init now points at the gauge call; whatever pointed at the gauge call
			// now points at the moved loop; the loop's own internal labels travel with it
			var loopLabels = loop[0].labels.ToList(); loop[0].labels.Clear();
			var callLabels = gaugeCall[0].labels.ToList(); gaugeCall[0].labels.Clear();
			codes.RemoveRange(call - 2, 3);
			codes.RemoveRange(loopStart, loop.Count);
			int insertAt = call - 2 - loop.Count; // old call position after the loop was cut
			loop[0].labels.AddRange(callLabels);
			codes.InsertRange(insertAt, loop);
			gaugeCall[0].labels.AddRange(loopLabels);
			codes.InsertRange(loopStart, gaugeCall);
			return codes;
		}

		// Full Armor - Hands and Feet rewrites every gloves/boots def (covers only Hands/Feet) to the Overhead layer so
		// they never conflict with armor it extends to those parts. UIR's doll classifier reads the layer before the
		// body part, so such items fall into Extra ("headgear" covering no head part) and the Hands/Feet cells stay
		// empty. Items on Overhead/EyeCover that cover hands or feet and no head, torso or leg group go to those cells.
		static Type uirDollSlot;
		static bool UirHandsFeetSlot(ThingDef def, ref object __result)
		{
			var props = def.apparel;
			var layers = props.layers;
			if (layers == null || !(layers.Contains(ApparelLayerDefOf.Overhead) || layers.Contains(ApparelLayerDefOf.EyeCover)))
				return true;
			bool feet = false, hands = false;
			foreach (var g in props.bodyPartGroups)
			{
				switch (g.defName)
				{
					case "Feet": feet = true; break;
					case "Hands": case "LeftHand": case "RightHand": hands = true; break;
					case "FullHead": case "UpperHead": case "Eyes": case "Teeth": case "Mouth": case "Jaw": case "Nose":
					case "Torso": case "Legs": case "Waist":
						return true;
				}
			}
			if (!feet && !hands) return true;
			__result = Enum.ToObject(uirDollSlot, feet ? 8 : 6); // DollSlot.Feet / DollSlot.Hands
			return false;
		}

		// Personal tweak: empty doll slots are captioned in Tiny with the layer's label, and modded layer labels
		// longer than ~9 letters (Packs Are Not Belts' "Mechanitor", "Exoskeleton", "Ammunition") wrap onto a second line.
		static void UirShortSlotLabel(ref string __result)
		{
			switch (__result)
			{
				case "Mechanitor": __result = "Mech."; break;
				case "Exoskeleton": __result = "Exo."; break;
				case "Ammunition": __result = "Ammo"; break;
			}
		}

		// Personal tweak: the gear hover card subtitle is one string, "Masterwork  ·  Hardleather  ·  x3", drawn in one
		// colour (the quality accent whenever the item has a quality), so the material looked quality-coloured too.
		// Only the quality word keeps the accent; the rest gets the card's default subtitle colour. The label is drawn
		// with GUI.color = subtitleColor, which tints rich-text colours, so both parts are tagged and the tint is white.
		static FieldInfo uirCardSubtitle, uirCardSubtitleColor;
		const string UirCardSeparator = "  ·  ";

		static void UirCardQualityOnlyColored(Thing thing, object __result)
		{
			if (__result == null || !thing.TryGetQuality(out _) || uirCardSubtitle.GetValue(__result) is not string subtitle)
				return;
			int cut = subtitle.IndexOf(UirCardSeparator, StringComparison.Ordinal);
			if (cut <= 0 || subtitle.IndexOf('<') >= 0) return;
			var accent = (Color)uirCardSubtitleColor.GetValue(__result);
			var plain = (Color)uirCardSubtitleColor.GetValue(Activator.CreateInstance(__result.GetType()));
			if (accent == plain) return;
			uirCardSubtitle.SetValue(__result, $"<color=#{QcHex(accent)}>{subtitle.Substring(0, cut)}</color><color=#{QcHex(plain)}>{subtitle.Substring(cut)}</color>");
			uirCardSubtitleColor.SetValue(__result, Color.white);
		}

		// Smart Medicine's stock-up picker lists drugs, medicine and vanilla HemogenPack only; other hemogen packs and
		// carried meals are plain Foods, so they never show. Postfix on the picker's filter lambda admits these defs.
		static readonly HashSet<string> SmStockUpDefs = new()
		{
			"VRE_HemogenPack_Animal", "VRE_HemogenPack_Corpse", "VRE_HemogenPack_Sanguophage",
			"MealSurvivalPack", "MealNutrientPackaged",
		};
		static void SmStockUpExtras(ThingDef t, ref bool __result) => __result |= SmStockUpDefs.Contains(t.defName);

		// JobGiver_DropUnusedInventory drops low-preferability food (hemogen packs are DesperateOnly) from a Home-area
		// pawn's inventory once it has not used raw food for 150000 ticks. Smart Medicine's keep check only covers the
		// drug loop, so stocked hemogen packs were dropped and fetched again. Drop is the one exit of both loops.
		static Func<Pawn, Thing, bool> smIsStocked;
		static bool SmKeepStockedItem(Pawn pawn, Thing thing) => !smIsStocked(pawn, thing);

		// JobGiver_StockUp.Skip gives a pawn with Doctor work no Stock Up job while any reachable pawn that is lying down
		// has an unsuspended operation, whether or not the operation can start. An Altered Carbon empty sleeve lies in
		// its casket forever, so one operation without its ingredient kept every doctor's Stock Up list empty. Vanilla
		// WorkGiver_DoBill marks a bill whose ingredient search failed (nextTickToSearchForIngredients, 500-600 ticks);
		// such a bill no longer counts. Postfix on Skip's surgery lambda; the tending lambda is untouched.
		static bool smStalledSurgeryLogged;
		static void SmStockUpDespiteStalledSurgery(Pawn p, ref bool __result)
		{
			if (!__result) return;
			int now = Find.TickManager.TicksGame;
			var bills = p.BillStack;
			for (int i = 0; i < bills.Count; i++)
				if (bills[i].ShouldDoNow() && now > bills[i].nextTickToSearchForIngredients) return;
			__result = false;
			if (smStalledSurgeryLogged) return;
			smStalledSurgeryLogged = true;
			Log.Message($"[Harmony3StrictCompat] Smart Medicine: {p.LabelShort}'s queued operation ({bills.Bills.Find(b => b.ShouldDoNow())?.Label}) is waiting for ingredients and no longer keeps doctors from stocking up");
		}

		// ---- UI Rethemed - Quests x Quality Colors: reward tiles and their tooltip titles ----------------
		// Reward labels reach the tiles without Quality Colors' tag, and the hover card strips tags from its title. A
		// postfix on the tile builder finds each tile's item through its click closure and wraps the quality word of
		// the label in the item's Quality Colors colour, as Quality Colors does in vanilla labels. UIR Core's
		// Theme.LabelTruncated truncates the raw string and would cut a tag, so a label carrying a Quality Colors tag
		// is truncated as plain text and its tags go back in over what is left of each span. The card title gets its
		// tags back after Core's HoverCard.Region strips them. Other coloured labels are left alone. Any UIR label or
		// tip title carrying a Quality Colors tag gets the same treatment.
		// The same postfix moves the market value from the pill beside the name (which took half the tile and cut the
		// name short) to the second line under it.
		static FieldInfo qcSettings, qcColors;
		static readonly Regex QcTag = new("<color=#([0-9A-Fa-f]{6})>", RegexOptions.Compiled);
		static string qcPendingTitle;
		static readonly Regex QcSpan = new("<color=#[0-9A-Fa-f]{6}>([^<]*)</color>", RegexOptions.Compiled);
		static Action<Rect, string, TextAnchor, Color, GameFont> uirqThemeLabel; // Theme.Label: theme fade and colours

		static Type uirqTile;
		static MethodInfo uirqTextDim;
		// The stack count shares the value line; it is drawn in the theme's dim text colour so the value stands out.
		static Color UirqDim() => (uirqTextDim ??= AccessTools.PropertyGetter(AccessTools.TypeByName("UIRethemed.Core.Theme"), "TextDim"))
			?.Invoke(null, null) is Color dim ? dim : new Color(0.7f, 0.7f, 0.7f);

		static void UirqRewardTiles(IList tiles)
		{
			var label = AccessTools.Field(uirqTile, "label");
			var line = AccessTools.Field(uirqTile, "line");
			var lineColor = AccessTools.Field(uirqTile, "lineColor");
			var silver = AccessTools.Field(uirqTile, "silver");
			var onClick = AccessTools.Field(uirqTile, "onClick");
			for (int i = 0; i < tiles.Count; i++)
			{
				object tile = tiles[i];
				if (silver.GetValue(tile) is float worth)
				{
					var count = line.GetValue(tile) as string;
					line.SetValue(tile, count.NullOrEmpty() ? worth.ToStringMoney() : $"<color=#{QcHex(UirqDim())}>{count}</color>   {worth.ToStringMoney()}");
					if ((Color)lineColor.GetValue(tile) == default) lineColor.SetValue(tile, Color.white);
					silver.SetValue(tile, null);
				}
				if (qcColors != null && label.GetValue(tile) is string text && UirqQualityOf(onClick.GetValue(tile) as Delegate) is { } quality
					&& qcColors.GetValue(qcSettings.GetValue(null)) is Dictionary<QualityCategory, Color> colors && colors.TryGetValue(quality, out var c))
					label.SetValue(tile, QcTagQuality(ColoredText.StripTags(text), ColoredText.StripTags(quality.GetLabel()), QcHex(c))); // Quality Colors tags GetLabel itself
				tiles[i] = tile;
			}
		}

		// The tile keeps no item reference; its click handler's closure does (a Thing, or the remembered def + quality).
		static QualityCategory? UirqQualityOf(Delegate click)
		{
			if (click?.Target is not { } closure) return null;
			foreach (var field in closure.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
			{
				var value = field.GetValue(closure);
				if (value is Thing thing && thing.TryGetQuality(out var quality)) return quality;
				if (value is ThingStuffPairWithQuality pair && pair.thing != null && pair.thing.HasComp(typeof(CompQuality))) return pair.Quality;
			}
			return null;
		}

		static string QcHex(Color c) => $"{Mathf.RoundToInt(c.r * 255f):X2}{Mathf.RoundToInt(c.g * 255f):X2}{Mathf.RoundToInt(c.b * 255f):X2}";

		static string QcQualityHex(string text)
		{
			if (text == null || text.IndexOf("<color=#", StringComparison.Ordinal) < 0) return null;
			if (qcColors.GetValue(qcSettings.GetValue(null)) is not Dictionary<QualityCategory, Color> colors) return null;
			foreach (Match m in QcTag.Matches(text))
				foreach (var c in colors.Values)
					if (string.Equals(m.Groups[1].Value, QcHex(c), StringComparison.OrdinalIgnoreCase))
						return m.Groups[1].Value;
			return null;
		}

		// Colours the last occurrence of the quality word ("good" in "Sling (good)"); the whole label if it has none.
		static string QcTagQuality(string plain, string word, string hex)
		{
			int i = word.NullOrEmpty() ? -1 : plain.LastIndexOf(word, StringComparison.Ordinal);
			return i < 0 ? $"<color=#{hex}>{plain}</color>" : plain.Insert(i + word.Length, "</color>").Insert(i, $"<color=#{hex}>");
		}

		// Replaces LabelTruncated for a label with a Quality Colors tag: same drawing (Repaint only, no word wrap),
		// but truncation measures and cuts the plain text.
		static bool UirqLabelQuality(Rect rect, string text, TextAnchor anchor, Color color, GameFont font)
		{
			if (QcQualityHex(text) == null) return true;
			if (Event.current.type != EventType.Repaint) return false;
			var oldFont = Text.Font;
			bool wrap = Text.WordWrap;
			Text.Font = font;
			Text.WordWrap = false;
			string plain = ColoredText.StripTags(text);
			float width = Mathf.CeilToInt(rect.width - 0.01f);
			if (Text.CalcSize(plain).x > width) text = QcTruncateKeepTags(text, plain, plain.Truncate(width));
			uirqThemeLabel(rect, text, anchor, color, font);
			Text.WordWrap = wrap;
			Text.Font = oldFont;
			return false;
		}

		// Puts back each colour span over what is left of its text; any other kind of tag drops all colour.
		static string QcTruncateKeepTags(string tagged, string plain, string cut)
		{
			if (QcSpan.Replace(tagged, "$1") != plain) return cut;
			int keep = cut.EndsWith("...") ? cut.Length - 3 : cut.Length, removed = 0;
			var spans = new List<(int start, int length, string open)>();
			foreach (Match m in QcSpan.Matches(tagged))
			{
				int start = m.Index - removed, length = m.Groups[1].Length;
				// A span cut short keeps its colour up to the end, "..." included.
				if (start < keep) spans.Add((start, (start + length <= keep ? start + length : cut.Length) - start, m.Value.Substring(0, 15))); // "<color=#RRGGBB>"
				removed += m.Length - length;
			}
			for (int i = spans.Count - 1; i >= 0; i--)
				cut = cut.Insert(spans[i].start + spans[i].length, "</color>").Insert(spans[i].start, spans[i].open);
			return cut;
		}

		// Region strips the title's tags and then calls Register; the tagged title is carried across and put back.
		static void UirqTipTitle(string title) => qcPendingTitle = QcQualityHex(title) == null ? null : title.Trim();
		static void UirqTipDone() => qcPendingTitle = null;
		static void UirqTipRegister(ref string title)
		{
			if (qcPendingTitle != null && title == ColoredText.StripTags(qcPendingTitle)) title = qcPendingTitle;
		}

		// Hauler's Dream shields Smart Medicine stock only while the stack is not tagged as its own haul. The tag spreads
		// to every inventory stack of a def the pawn hauls, so a stocked stack gets tagged, HD unloads part of it, Stock Up
		// fetches it back into the same tagged stack, and the stack's tag age ends in the "Cannot unload inventory"
		// alert. KeepCountOf is the keep count HD honours on tagged stacks too (drug policy, loadouts): count the stock
		// there. Max, not sum: Stock Up and the other sources each fill the same inventory up to their own count.
		static Func<Pawn, ThingDef, int> smStockCountOf;
		static void HdKeepStockUpCount(Pawn pawn, ThingDef def, ref int __result)
		{
			if (pawn?.inventory != null && def != null) __result = Math.Max(__result, smStockCountOf(pawn, def));
		}

		// ---- Hospitality guests: null area in PawnCanAutomaticallyHaul ------------------------------------
		// Hospitality makes guests care about forbidden cells and answers InAllowedArea from the guest area, but a guest's
		// playerSettings.allowedAreas stays empty. For food outside the guest area vanilla then builds its fail reason from
		// EffectiveAreaRestrictionInPawnCurrentMap.Label on null. CookFillHopper is the one work giver that reaches this
		// with forbidden things, because it walks every food item on the map without the scanner's forbidden check.
		static IEnumerable<CodeInstruction> HaulAreaLabelNullSafe(IEnumerable<CodeInstruction> instructions)
		{
			var label = AccessTools.PropertyGetter(typeof(Area), nameof(Area.Label));
			int replaced = 0;
			foreach (var code in instructions)
			{
				if (code.Calls(label))
				{
					code.opcode = OpCodes.Call;
					code.operand = AccessTools.Method(typeof(Harmony3StrictCompatMod), nameof(AreaLabelOrGuest));
					replaced++;
				}
				yield return code;
			}
			if (replaced != 1)
				Log.Error($"[Harmony3StrictCompat] PawnCanAutomaticallyHaul: expected one Area.Label call, replaced {replaced}");
		}

		static string AreaLabelOrGuest(Area area) => area?.Label ?? "guest area";

		// ---- Unburned + VEF: reach melee weapons never auto-attack while drafted --------------------------
		// Unburned's prefix is a full copy of JobDriver_Wait.CheckForAutoAttack that always skips the original, so VEF's
		// transpiler on the original never runs. Its copy still treats every melee verb as "not a shooter". Same test
		// VEF injects: a melee verb with more reach than adjacent goes on to the target search.
		static Func<Verb, bool> vefIsVanillaMelee;
		static bool VerbIsAdjacentMelee(Verb verb) => verb.verbProps.IsMeleeAttack && vefIsVanillaMelee(verb);

		static IEnumerable<CodeInstruction> UnburnedKeepReachAutoAttack(IEnumerable<CodeInstruction> instructions)
		{
			var codes = instructions.ToList();
			var verbProps = AccessTools.Field(typeof(Verb), nameof(Verb.verbProps));
			var isMelee = AccessTools.PropertyGetter(typeof(VerbProperties), nameof(VerbProperties.IsMeleeAttack));
			int replaced = 0;
			for (int i = codes.Count - 2; i >= 0; i--)
			{
				if (codes[i].opcode == OpCodes.Ldfld && Equals(codes[i].operand, verbProps) && codes[i + 1].Calls(isMelee))
				{
					codes[i] = new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Harmony3StrictCompatMod), nameof(VerbIsAdjacentMelee))).MoveLabelsFrom(codes[i]);
					codes.RemoveAt(i + 1);
					replaced++;
				}
			}
			if (replaced != 1)
				Log.Error($"[Harmony3StrictCompat] Unburned auto-attack: expected one melee verb check, replaced {replaced}");
			return codes;
		}

		// VRE Archon's raid strategy (VREA_ArchonRaidStrategy, letter "Archon raid", LordJob_ArchonRaid: kidnap the
		// downed and leave) has weight 1 for every faction but mechanoids and no faction check. Vanilla only drops it
		// for other factions because its one arrival mode accepts nothing but VRE_Archons, and that arrival check is
		// skipped when the raid already has an arrival mode: Simple Leadership's raids preset EdgeWalkIn, so an 81-man
		// bandit raid came in as an "Archon raid". VRE's own Archon incident sets the strategy directly, not through here.
		static void ArchonStrategyArchonsOnly(RaidStrategyWorker __instance, IncidentParms parms, ref bool __result)
		{
			if (__result && __instance.def.defName == "VREA_ArchonRaidStrategy" && parms.faction?.def.defName != "VRE_Archons")
				__result = false;
		}

		// VRE Archon's raid arrival (PawnsArrivalModeWorker_ArchonRaidArrival.Arrive) picks 2-4 random raiders to skip
		// in next to the colony and walks the rest in, but both loops index the full pawns list: the first spawns
		// pawns[0..k) instead of the picked ones, the second spawns pawns[0..n-k) again. So k raiders log "Tried to spawn
		// X but it's already spawned" and the last k are never spawned: they stay in the raid lord, off every map and
		// not world pawns (reproduced 2026-11-26: 17 Archons, 3 errors, 3 missing from the save). Same steps with the
		// right lists; a raid of 4 or fewer is all skip-ins either way.
		static FleckDef archonSkipFlash;

		static bool ArchonRaidArrivalRightPawns(List<Pawn> pawns, IncidentParms parms)
		{
			var map = (Map)parms.target;
			archonSkipFlash ??= DefDatabase<FleckDef>.GetNamedSilentFail("VREA_PsycastSkipFlashGreen");
			var skip = pawns.InRandomOrder().Take(new IntRange(2, 4).RandomInRange).ToList();
			foreach (var pawn in skip)
			{
				var cell = map.AllCells.Where(x => x.Walkable(map) && map.reachability.CanReachColony(x)).RandomElement();
				GenSpawn.Spawn(pawn, cell, map, parms.spawnRotation, WipeMode.Vanish);
				if (archonSkipFlash == null) continue;
				var flash = FleckMaker.GetDataAttachedOverlay(pawn, archonSkipFlash, Vector3.zero);
				flash.link.detachAfterTicks = 5;
				map.flecks.CreateFleck(flash);
			}
			foreach (var pawn in pawns)
				if (!skip.Contains(pawn))
					GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(parms.spawnCenter, map, 8), map, parms.spawnRotation, WipeMode.Vanish);
			return false;
		}

		// RestUtility.FindBedFor: the medical-bed search starts at sleeper.Position and its validator reads sleeper.Map,
		// while the normal-bed search uses PositionHeld / MapHeld. A sick baby already carried (BringBabyToSafety right
		// after breastfeeding) is unspawned: "Did FindClosestThing with start out of bounds" once per bed def, and the
		// baby gets a normal bed. Swap the one getter in each method for its Held version (FindBedFor: Position, the
		// medical validator closure: Map); identical for a spawned sleeper.
		static IEnumerable<CodeInstruction> MedBedSearchHeld(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
		{
			string prop = __originalMethod.Name == "FindBedFor" ? "Position" : "Map";
			var from = AccessTools.PropertyGetter(typeof(Thing), prop);
			var to = AccessTools.PropertyGetter(typeof(Thing), prop + "Held");
			int replaced = 0;
			foreach (var code in instructions)
			{
				if (code.Calls(from))
				{
					code.opcode = OpCodes.Callvirt;
					code.operand = to;
					replaced++;
				}
				yield return code;
			}
			if (replaced != 1)
				Log.Error($"[Harmony3StrictCompat] Medical bed search for a carried pawn: expected one Thing.{prop} read in {__originalMethod.Name}, replaced {replaced}");
		}

		// Vanilla runs every map's MapComponentUpdate each frame, outside its "Find.CurrentMap == this" draw block.
		// Vanilla Loot Beams draws from there with only a world-view check, so a beam on the home map showed at the
		// same cell on the asteroid being viewed. Skip the update (rescan and draw) for maps not on screen.
		static bool VlbCurrentMapOnly(MapComponent __instance) => __instance.map == Find.CurrentMap;

		static void HcGroupEnter() => hcInGroup = true;
		static void HcGroupExit() => hcInGroup = false;

		// Height to add to a 22 px row, 0 when the label fits on one line beside the value.
		static float HcExtraHeight(string label, string value, float width, out float labelWidth)
		{
			labelWidth = width;
			if (label.NullOrEmpty() || value.NullOrEmpty()) return 0f;
			var font = Text.Font;
			bool wrap = Text.WordWrap;
			Text.Font = GameFont.Small;
			Text.WordWrap = false;
			labelWidth = width - Text.CalcSize(value).x - 8f;
			float extra = 0f;
			if (Text.CalcSize(label).x > labelWidth)
			{
				Text.WordWrap = true;
				extra = Mathf.Max(0f, Text.CalcHeight(label, labelWidth) - 22f);
			}
			Text.WordWrap = wrap;
			Text.Font = font;
			return extra;
		}

		// LineHeight(Card c, Line line); Line is a struct, read boxed
		static void HcLineHeight(object[] __args, ref float __result)
		{
			var line = __args[1];
			if (hcIcon.GetValue(line) != null || hcBar.GetValue(line) != null || hcAccent.GetValue(line) != null) return;
			string label = (string)hcLabel.GetValue(line), value = (string)hcValue.GetValue(line);
			if (label.NullOrEmpty() || value.NullOrEmpty()) return;
			__result += HcExtraHeight(label, value, (float)hcGroupBodyWidth.Invoke(null, [__args[0]]), out _);
		}

		static bool HcWrapStatLine(ref float y, float x, float width, Texture icon, string label, string value, Color? valueColor, float? bar, Color? labelColor)
		{
			if (!hcInGroup || icon != null || bar.HasValue) return true;
			float extra = HcExtraHeight(label, value, width, out float labelWidth);
			if (extra <= 0f) return true;
			bool wrap = Text.WordWrap;
			Text.WordWrap = true;
			hcHoverGlow?.Invoke(new Rect(x, y, width, 22f + extra), 0.08f, new Rect(x - 6f, y, width + 12f, 22f + extra)); // StatLine's glow, over the taller row
			hcThemeLabel(new Rect(x, y, labelWidth, 22f + extra), label, TextAnchor.UpperLeft, labelColor ?? hcTextBright(), GameFont.Small);
			Text.WordWrap = false;
			hcThemeLabel(new Rect(x, y, width, 22f), value, TextAnchor.UpperRight, valueColor ?? Color.white, GameFont.Small);
			Text.WordWrap = wrap;
			y += 24f + extra; // StatLineSpan(false)
			return false;
		}

		// HoverCard.AddText turns a paragraph whose first line ends in ':' into a group and that line into the group
		// title, drawn in a 24 px header without room to wrap. Vanilla Trait.TipString ends a suppressed trait's tip
		// with "Suppressed: This trait has been suppressed by ... removed:" over the list of reasons, so that whole
		// sentence became the title and spilled over the group above and under its own rows. A long title with ": "
		// is split there: the part before stays the title, the rest becomes the group's first text row (wraps).
		// 48 characters is UIR's own cap for a row label (ParseLine); real section titles are short.
		static FieldInfo hcCardGroups, hcGroupTitle, hcGroupLines;
		static ConstructorInfo hcLineCtor; // Line(string label, string value), a struct
		static void HcSentenceGroupTitle(object card)
		{
			foreach (var group in (IList)hcCardGroups.GetValue(card))
			{
				var title = hcGroupTitle.GetValue(group) as string;
				int cut = title == null || title.Length <= 48 ? -1 : title.IndexOf(": ", StringComparison.Ordinal);
				if (cut <= 0) continue;
				hcGroupTitle.SetValue(group, title.Substring(0, cut).Trim());
				((IList)hcGroupLines.GetValue(group)).Insert(0, hcLineCtor.Invoke([title.Substring(cut + 2).Trim(), null]));
			}
		}

		// ---- Designator Shapes flood fill runs through doors -----------------------------------------------------
		// Shapes' flood fill stops at a thing (or blueprint of one) that covers the floor or whose architect category
		// is literally "Structure" (private FloodFill.IsStructure). Better Architect Menu moves DoorBase to
		// Ferny_Doors, so doors stop counting and a floor fill leaks through every door. Walls still stop it because
		// they cover the floor. Count doors as structure again: Building_Door subclasses, plus anything BAM files under
		// Ferny_Doors. IsStructure is private and only Shapes' flood fill calls it, so nothing else sees this.
		static void DsDoorIsStructure(Def d, ref bool __result)
		{
			if (!__result && d is ThingDef td && (td.IsDoor || td.designationCategory?.defName == "Ferny_Doors"))
				__result = true;
		}

		// ---- Hauler's Dream: a bulk-hauled load goes straight back where it came from (net-zero loop) ------------
		// HD books "N units of this def are on their way to that storage" per pawn, and its IsGoodStoreCell postfix
		// refuses a storage whose free room is used up by such claims. A pawn's own claim is meant to be ignored
		// while it carries the load (StorageCommitments.IsDelivering). For a load in the inventory that test compares
		// Thing.ParentHolder (the Pawn_InventoryTracker) with inventory.innerContainer (a ThingOwner): never equal, so
		// it is always false. A bulk haul that claims all the free room of its destination (the usual case with a
		// Kanban cap, a nearly full feeder, fridge, hopper or log pile) then finds that destination "full of its own
		// claim" when it unloads, and vanilla's search falls through to the next priority: the storage the load just
		// left. Pawns with only hauling work (Lifters) pick the same stack again at once: 5-6 round trips a second
		// until HD backs the stack off ("bulk-hauled 6 times ... net-zero", "yielded no actual job"); food meant for
		// the fridge stays in the cellar. Found with a probe on 2026-11-15: at unload hdFree=0 for the feeder, and
		// hdFree=259 (the load) right after HD moved the claim. Count an inventory load as delivering.
		static void HdInventoryIsDelivering(Pawn asker, Thing subject, ref bool __result)
		{
			if (!__result && asker != null && subject is { Spawned: false } && subject.ParentHolder is Pawn_InventoryTracker inv && inv.pawn == asker)
				__result = true;
		}

		// ---- Hauler's Dream: "Cannot unload inventory" for pawns that cannot get up ------------------------------
		// HD's alert (Alert_CannotUnloadInventory.Evaluate) skips only drafted pawns. A pawn under anesthetic or
		// otherwise downed, or one in deathrest (days), keeps its hauled items in bed and shows as stuck once the
		// tags pass the alert's hours. Skipping Evaluate leaves its result at the enum default, UnloadFault.None,
		// which also clears the pawn's grace clock, so once it is up the alert waits the usual grace hour again.
		static bool HdNoUnloadAlertWhileImmobile(Pawn p) => p == null || !(p.Downed || p.Deathresting);

		// ---- Unique Melee Weapons: an ended warband quest keeps its unspawned raiders in the save --------------------
		// QuestPart_SpawnWarband holds the pre-generated warband (leader + raiders, deep-saved) until the site map
		// generates. When the quest ends without a visit (30-day timeout) the part never drops them, while the game
		// removes their temporary faction and its ideoligion. The next load warns "Could not resolve reference to
		// object with loadID Ideo_N" (once: the next save writes null), and the save keeps ~580 KB of pawns that
		// can never spawn.
		// Discard them when the quest cleans up, and once after load for quests that ended before this fix.
		static Type umwWarbandPart;
		static FieldInfo umwWarbandPawns;

		static void UmwDiscardWarband(Quest __instance)
		{
			foreach (var part in __instance.PartsListForReading)
			{
				if (part.GetType() != umwWarbandPart || umwWarbandPawns.GetValue(part) is not List<Pawn> { Count: > 0 } pawns)
					continue;
				foreach (var pawn in pawns)
				{
					try
					{
						if (pawn is { Spawned: false, Destroyed: false, Discarded: false } && !pawn.IsWorldPawn())
							Find.WorldPawns.PassToWorld(pawn, PawnDiscardDecideMode.Discard);
					}
					catch (Exception e)
					{
						Log.Warning($"[Harmony3StrictCompat] Unique Melee Weapons warband: could not discard {pawn}: {e.Message}");
					}
				}
				pawns.Clear();
			}
		}

		static void UmwDiscardEndedWarbands() => LongEventHandler.ExecuteWhenFinished(() =>
		{
			foreach (var quest in Find.QuestManager.QuestsListForReading)
				if (quest.Historical)
					UmwDiscardWarband(quest);
		});

		// ---- Hauler's Dream: a bill job restarts ten times a tick while another pawn carries its ingredient ---------
		// "Share for crafting" adds tagged stacks from other player pawns' inventories (mechs included) to a bill's
		// ingredient candidates. Only HD's batch job can take such a stack, and its JobOnThing route makes one only for
		// a bill the player marked as batch and a pawn that may batch it. Otherwise the job stays a vanilla DoBill
		// pointing at an item that is not on the map; its go-to-ingredient toil fails at once and JobGiver_Work hands
		// out the same job again: "<pawn> started 10 jobs in one tick. newJob=DoBill". Seen at smelters and a brewery
		// on 2026-11-18; the probe below caught it: queueB0=RawHops x35 spawned=False holder=Pawn_InventoryTracker
		// (Agrihand 1), bill=Make_Wort, worker Dragon. (My first reading, "unstackable items only", was wrong.)
		// So: unless this bill and worker can get the batch job, take other pawns' inventory stacks back out of the
		// candidates, and vanilla picks ingredients that are on the map. Second line of defense for a batch plan that
		// turns out infeasible: a vanilla DoBill that still targets another pawn's inventory is not handed out.
		static MethodInfo hdIsBatchBill, hdCanPawnBatch, hdInstance;

		// ---- Hauler's Dream: "meet in the middle" walk outlives the job it was for -------------------------------------
		// With "meet in the middle" on, HD's bill, food, drug and construction-delivery routes call
		// SharedInventoryApproach.MaybeApproach when a job would use a stack from an idle pawn's inventory: the carrier
		// gets an ordered (playerForced) Goto with the worker as target, no expiry and nothing that ends it. When the
		// worker never starts that job, the carrier follows the worker until it reaches it, shown as a forced job.
		// The bill case always ends that way here: HD's approach postfix on WorkGiver_DoBill.JobOnThing runs before
		// HdNoBillOnForeignInventory (Priority.Last) drops the same job. Seen 2026-11-28: Sinav (9 vacstone chunks in
		// her inventory) on a forced Goto after Leah, who was mining, then idle; Sarmiento earlier after another pawn.
		// The walk now lasts only while the worker's current job targets something in the carrier's inventory.
		static void HdApproachEndsWithNeed(Thing carriedStack, Pawn worker)
		{
			if (worker == null || !(carriedStack?.ParentHolder is Pawn_InventoryTracker { pawn: { } carrier })) return;
			var job = carrier.CurJob;
			// Only the job MaybeApproach just started; it does not re-issue while the carrier walks, but the postfix
			// still runs then and would stack a second condition.
			if (job?.def != JobDefOf.Goto || !job.playerForced || job.targetA.Thing != worker || job.startTick != Find.TickManager.TicksGame) return;
			carrier.jobs.curDriver.AddEndCondition(() => JobUsesInventoryOf(worker.CurJob, carrier) ? JobCondition.Ongoing : JobCondition.Incompletable);
		}

		static bool JobUsesInventoryOf(Job job, Pawn carrier)
		{
			if (job == null) return false;
			if (InInventoryOf(job.targetA.Thing, carrier) || InInventoryOf(job.targetB.Thing, carrier) || InInventoryOf(job.targetC.Thing, carrier)) return true;
			if (job.targetQueueA != null)
				foreach (var t in job.targetQueueA) if (InInventoryOf(t.Thing, carrier)) return true;
			if (job.targetQueueB != null)
				foreach (var t in job.targetQueueB) if (InInventoryOf(t.Thing, carrier)) return true;
			return false;
		}

		static bool InInventoryOf(Thing thing, Pawn carrier) => thing?.ParentHolder is Pawn_InventoryTracker inv && inv.pawn == carrier;

		static bool HeldByOtherPawn(Thing thing, Pawn worker) =>
			thing is { Spawned: false } && thing.ParentHolder is Pawn_InventoryTracker inv && inv.pawn != worker;

		static void HdShareOnlyForBatchJobs(Pawn worker, Bill bill, List<Thing> outList)
		{
			if (outList == null || worker == null || bill == null) return;
			bool decided = false, batch = false;
			for (int i = outList.Count - 1; i >= 0; i--)
			{
				if (!HeldByOtherPawn(outList[i], worker)) continue;
				if (!decided)
				{
					decided = true;
					var hd = hdInstance.Invoke(null, null);
					batch = hd != null && (bool)hdIsBatchBill.Invoke(hd, new object[] { bill })
						&& (bool)hdCanPawnBatch.Invoke(null, new object[] { worker, bill });
					if (batch) return;
				}
				outList.RemoveAt(i);
			}
		}

		// ---- Vanilla fill-hopper job skips the store-cell check -------------------------------------------------
		// WorkGiver_CookFillHopper.HopperFillFoodJob hands the hopper cell straight to HaulToCellStorageJob without
		// StoreUtility.IsGoodStoreCell, which every normal haul destination passes. Hauler's Dream refuses a cell there
		// once its storage group's room is all claimed by pawns already on their way, then clamps a job built anyway to
		// at least 1. Seen 2026-11-27: kitchen hoppers capped at 300 by Kanban, 46 free and about 90 claimed; every
		// cook, Omniservant and Lifter walked insect meat over from the landed gravship one piece per trip (12 of 12
		// probed jobs were this path, IsGoodStoreCell false on all). The fill job now needs the hopper cell to pass
		// IsGoodStoreCell for that pawn and food; the haul-aside job for a blocking item is left alone.
		static void HopperFillNeedsGoodCell(Pawn pawn, ISlotGroupParent hopperSgp, ref Job __result)
		{
			if (__result?.def == JobDefOf.HaulToCell && hopperSgp is Thing hopper && __result.targetB.Cell == hopper.Position
				&& __result.targetA.Thing is { } food && !StoreUtility.IsGoodStoreCell(hopper.Position, hopper.Map, food, pawn, pawn.Faction))
				__result = null;
		}

		// ---- Vanilla Wounded tale recomputes the fight room on every hit ---------------------------------------------
		// Pawn_HealthTracker.PreApplyDamage records a Wounded tale (no ignoreChance) for every violent hit on a flesh
		// pawn. The tale's TaleData_Surroundings reads room.Role and three room stats; blood, filth and corpses keep the
		// fight room dirty, so nearly every hit runs Room.UpdateRoomStatsAndRole (all role workers, wealth, beauty).
		// Seen 2026-11-28, 100 insects in melee indoors: 4.9 s of an 18.5 s tick sample. While a Wounded tale is built,
		// a dirty room that has been computed before hands out its last role and stats; the dirty flag is put back, so
		// every other reader still recomputes. Only the short-lived Wounded tale can hold slightly old room values.
		// ponytail: no age limit on the old values; add a per-room refresh every N ticks if tale text ever matters.
		[ThreadStatic] static bool woundedTale;   // per thread: a tale on one thread must not change room reads on another
		static bool woundedReported;
		static int woundedTales, woundedKept;
		static AccessTools.FieldRef<Room, bool> roomStatsDirty;
		static AccessTools.FieldRef<Room, RoomRoleDef> roomRole;

		[ThreadStatic] internal static bool recordingTale; // any tale, for FightTickWalks' pawn list reuse

		static void WoundedTaleBegin(TaleDef def)
		{
			if (def == TaleDefOf.Wounded) woundedTale = true;
			recordingTale = true;
			FightTickWalks.TaleBoundary();
		}

		static Exception WoundedTaleEnd(Exception __exception)
		{
			woundedTale = false;
			recordingTale = false;
			FightTickWalks.TaleBoundary();
			return __exception;
		}

		static void WoundedTaleKeepRoomStats(IntVec3 c, Map map, out Room __state)
		{
			__state = null;
			if (!woundedTale) return;
			roomStatsDirty ??= AccessTools.FieldRefAccess<Room, bool>("statsAndRoleDirty");
			roomRole ??= AccessTools.FieldRefAccess<Room, RoomRoleDef>("role");
			var room = c.GetRoomOrAdjacent(map, RegionType.Set_All);
			if (room != null && roomStatsDirty(room) && roomRole(room) != null)
			{
				roomStatsDirty(room) = false;
				__state = room;
				woundedKept++;
			}
			if (!woundedReported && ++woundedTales >= 300)
			{
				woundedReported = true;
				Log.Message($"[Harmony3StrictCompat] Wounded tale room stats: {woundedKept} of {woundedTales} tales used the room's last stats instead of recomputing a dirty room");
			}
		}

		static Exception WoundedTaleRoomDirtyAgain(Room __state, Exception __exception)
		{
			if (__state != null) roomStatsDirty(__state) = true;
			return __exception;
		}

		// ---- Vanilla fill-hopper search asks reach for food the hopper will never take ------------------------------
		// For an empty hopper HopperFillFoodJob walks every FoodSourceNotPlantOrTree thing on the map and runs
		// PawnCanAutomaticallyHaul (a reach check, a near-full region flood after each reach-cache clear) on every raw
		// food stack before it asks the hopper's own filter and the storage priority. Seen 2026-11-27: one empty paste
		// hopper, about 300 raw stacks, a wildfire clearing the reach cache every 37 ticks: 0.68 s of a 42.8 s tick
		// sample, nearly all reach. This is the vanilla method (fingerprinted) with the two cheap tests moved ahead of
		// the haul check: the same thing in the same list order becomes the job, and the "only food is in higher
		// priority storage" reason is still set only for food the pawn could haul. Only the right-click reason can
		// differ: vanilla's haul check may name a reason (burning, reserved) for food the hopper refuses anyway.
		static int hopperSearches, hopperHaulChecks, hopperHaulSkips;
		static bool hopperReported;
		static string hopperHigherPriorityTrans, hopperNoFoodTrans;

		static bool HopperFillCheapTestsFirst(Pawn pawn, ISlotGroupParent hopperSgp, bool forced, ref Job __result)
		{
			var building = (Building)hopperSgp;
			var accept = pawn.Map.haulDestinationManager.SlotGroupAt(building.Position)?.Settings;
			var own = hopperSgp.GetSlotGroup()?.Settings;
			if (accept == null || own == null) return true;   // vanilla throws here; let it
			__result = null;
			if (!pawn.CanReserveAndReach(building.Position, PathEndMode.Touch, pawn.NormalMaxDanger())) return false;
			ThingDef thingDef = null;
			Thing firstItem = building.Position.GetFirstItem(building.Map);
			if (firstItem != null)
			{
				if (!Building_NutrientPasteDispenser.IsAcceptableFeedstock(firstItem.def))
				{
					if (!firstItem.IsForbidden(pawn)) __result = HaulAIUtility.HaulAsideJobFor(pawn, firstItem);
					return false;
				}
				thingDef = firstItem.def;
			}
			var list = thingDef != null ? pawn.Map.listerThings.ThingsOfDef(thingDef)
				: pawn.Map.listerThings.ThingsInGroup(ThingRequestGroup.FoodSourceNotPlantOrTree);
			var hopperPriority = (int)own.Priority;
			bool higherOnly = false;
			for (int i = 0; i < list.Count; i++)
			{
				Thing thing = list[i];
				if (!thing.def.IsNutritionGivingIngestible || (thing.def.ingestible.preferability != FoodPreferability.RawBad
					&& thing.def.ingestible.preferability != FoodPreferability.RawTasty)) continue;
				if (!accept.AllowedToAccept(thing)) { hopperHaulSkips++; continue; }
				if ((int)StoreUtility.CurrentStoragePriorityOf(thing, forced) >= hopperPriority)
				{
					// vanilla only sets the reason again here, so one haulable stack in better storage is enough
					if (higherOnly) { hopperHaulSkips++; continue; }
					hopperHaulChecks++;
					if (HaulAIUtility.PawnCanAutomaticallyHaul(pawn, thing, forced))
					{
						higherOnly = true;
						JobFailReason.Is(hopperHigherPriorityTrans ??= "TheOnlyAvailableFoodIsInStorageOfHigherPriority".Translate());
					}
					continue;
				}
				hopperHaulChecks++;
				if (!HaulAIUtility.PawnCanAutomaticallyHaul(pawn, thing, forced)) continue;
				if (HaulAIUtility.HaulToCellStorageJob(pawn, thing, building.Position, fitInStoreCell: true) is { } job)
				{
					__result = job;
					break;
				}
			}
			if (__result == null && !higherOnly) JobFailReason.Is(hopperNoFoodTrans ??= "NoFoodToFillHopper".Translate());
			if (!hopperReported && ++hopperSearches >= 300)
			{
				hopperReported = true;
				Log.Message($"[Harmony3StrictCompat] Hopper fill search: {hopperSearches} searches ran {hopperHaulChecks} haul checks and skipped {hopperHaulSkips} for food the hopper refuses or that sits in better storage");
			}
			return false;
		}

		// QualityBuilder: every time a good-enough builder gets a FinishFrame job on a designated frame, the postfix
		// on WorkGiver_ConstructFinishFrames.JobOnThing looks for worse builders already on that frame. It copies
		// MapPawns.PawnsInFaction, which builds AllPawns, which walks every thing holder on the map for unspawned
		// pawns (ThingOwnerUtility.GetAllThingsRecursively). Its 600 tick cooldown per frame starts only when a
		// pawn is really kicked. Smarter Construction's closest-frame search runs JobOnThing on every frame of the
		// map before sorting, so with many frames this walk ran once per frame per search: 1.06 s of a 17.45 s tick
		// sample (2026-11-28). The loop only acts on pawns whose current job is FinishFrame on that frame;
		// Pawn.DeSpawn stops the current job, so an unspawned pawn never matches and the game's ready-made list of
		// spawned colony pawns gives the same kicks. The kick ends jobs without starting new ones, so list order
		// does not matter.
		static bool qbKickSwapped, qbKickReported;
		static int qbKickScans;

		static IEnumerable<CodeInstruction> QbKickScanSpawnedOnly(IEnumerable<CodeInstruction> instructions)
		{
			var all = AccessTools.Method(typeof(MapPawns), nameof(MapPawns.PawnsInFaction));
			var spawned = AccessTools.Method(typeof(MapPawns), nameof(MapPawns.SpawnedPawnsInFaction));
			int swapped = 0;
			foreach (var ins in instructions)
			{
				if (ins.operand is MethodInfo m && m == all)
				{
					ins.operand = spawned;
					swapped++;
				}
				yield return ins;
			}
			qbKickSwapped = swapped == 1;
			if (!qbKickSwapped)
				Log.Error($"[Harmony3StrictCompat] QualityBuilder kickUnqualifiedBuilders: expected 1 PawnsInFaction call, swapped {swapped}");
		}

		static void QbKickScanCount(Thing frame)
		{
			if (qbKickReported || !qbKickSwapped || ++qbKickScans < 300) return;
			qbKickReported = true;
			Log.Message($"[Harmony3StrictCompat] Quality Builder kick scan: {qbKickScans} scans read the list of spawned colony pawns ({frame.Map?.mapPawns.SpawnedPawnsInFaction(Faction.OfPlayer).Count} now) instead of walking every thing holder on the map");
		}

		static void HdNoBillOnForeignInventory(ref Job __result, Pawn pawn)
		{
			if (__result?.def != JobDefOf.DoBill || __result.targetQueueB == null) return;
			foreach (var target in __result.targetQueueB)
				if (HeldByOtherPawn(target.Thing, pawn)) { __result = null; return; }
		}

		// ---- TEMPORARY probe: "<pawn> started 10 jobs in one tick" -------------------------------------------------
		// The vanilla error names the job and target A only. Log every target of the job that was about to start: where
		// it is, who holds it, whether it is forbidden for this pawn or outside its allowed area, whether it can be
		// reserved, plus the bill and bench state. One warning line per error, read by Tools/rwwatch.py.
		[ThreadStatic] static Job probeJob;
		[ThreadStatic] static Pawn probePawn;

		static void JobLoopProbeRemember(Job newJob, Pawn ___pawn)
		{
			probeJob = newJob;
			probePawn = ___pawn;
		}

		static void JobLoopProbe(Pawn pawn, string message)
		{
			if (message == null || !message.Contains("jobs in one tick") || probeJob == null || probePawn != pawn) return;
			try
			{
				var job = probeJob;
				var sb = new StringBuilder("[Harmony3StrictCompat] job-loop probe: ");
				sb.Append(pawn.LabelShort).Append(' ').Append(job.def.defName).Append(" at ").Append(pawn.Position)
					.Append(" area=").Append(pawn.playerSettings?.EffectiveAreaRestrictionInPawnCurrentMap?.Label ?? "none")
					.Append(" playerForced=").Append(job.playerForced).Append(" count=").Append(job.count);
				ProbeTarget(sb, pawn, "A", job.targetA);
				ProbeTarget(sb, pawn, "B", job.targetB);
				ProbeTarget(sb, pawn, "C", job.targetC);
				if (job.targetQueueB != null)
					for (int i = 0; i < job.targetQueueB.Count && i < 6; i++)
					{
						ProbeTarget(sb, pawn, "queueB" + i, job.targetQueueB[i]);
						if (job.countQueue != null && i < job.countQueue.Count) sb.Append(" want=").Append(job.countQueue[i]);
					}
				if (job.bill != null)
					sb.Append(" | bill=").Append(job.bill.recipe?.defName).Append(" shouldDoNow=").Append(job.bill.ShouldDoNow())
						.Append(" deleted=").Append(job.bill.DeletedOrDereferenced);
				if (job.targetA.Thing is IBillGiver giver)
					sb.Append(" benchUsable=").Append(giver.CurrentlyUsableForBills());
				Log.Warning(sb.ToString());
			}
			catch (Exception e)
			{
				Log.Warning("[Harmony3StrictCompat] job-loop probe failed: " + e.Message);
			}
		}

		static void ProbeTarget(StringBuilder sb, Pawn pawn, string tag, LocalTargetInfo target)
		{
			if (!target.IsValid) return;
			sb.Append(" | ").Append(tag).Append('=');
			if (target.Thing is not { } thing)
			{
				sb.Append(target.Cell).Append(" inArea=").Append(target.Cell.InAllowedArea(pawn));
				return;
			}
			sb.Append(thing.def.defName).Append(" x").Append(thing.stackCount).Append(' ').Append(thing.ThingID)
				.Append(" spawned=").Append(thing.Spawned).Append(" destroyed=").Append(thing.Destroyed);
			if (thing.ParentHolder is { } holder && holder is not Map)
				sb.Append(" holder=").Append(holder.GetType().Name).Append('(').Append((holder as Pawn_InventoryTracker)?.pawn?.LabelShort
					?? (holder as Pawn_CarryTracker)?.pawn?.LabelShort ?? holder.ToString()).Append(')');
			if (thing.ParentHolder is Pawn_InventoryTracker { pawn: { Spawned: true } carrier })
				sb.Append(" holderPos=").Append(carrier.Position).Append(" holderInArea=").Append(carrier.Position.InAllowedArea(pawn));
			if (thing.Spawned)
				sb.Append(" pos=").Append(thing.Position).Append(" inArea=").Append(thing.Position.InAllowedArea(pawn))
					.Append(" forbidden=").Append(thing.IsForbidden(pawn)).Append(" canReserve=").Append(pawn.CanReserve(thing))
					.Append(" reach=").Append(pawn.CanReach(thing, PathEndMode.Touch, Danger.Deadly));
		}

		// ---- Giddy-Up 2: Mount job restarts ten times a tick for an animal the rider may not touch -----------------
		// JobDriver_Mount fails on a forbidden target (for a pawn that includes standing outside the rider's allowed
		// area), but IsMountable never tests that, so auto-mount picks the same animal again the moment the Mount job
		// dies: "<pawn> started 10 jobs in one tick. newJob=Mount" (2026-11-18, a meadow ave). Refuse such an animal
		// with the test the job driver itself uses.
		static void GuNoForbiddenMount(Pawn animal, Pawn rider, bool checkState, ref bool __result)
		{
			if (__result && checkState && rider is { Spawned: true } && animal is { Spawned: true } && animal.IsForbidden(rider))
				__result = false;
		}

		// ---- Friendly raids arrive dressed for the cold ------------------------------------------------------------
		// Vanilla gives a generated pawn a parka and a hat when the tile is cold; at extreme cold (-76 C on 2026-11-18)
		// that is far from enough, and RimPacts' defense-pact reinforcements (IncidentWorker_RaidFriendly, 151 pawns
		// that day) stand around after the fight and freeze. Dress for the Weather only covers neutral groups unless
		// "raiders come prepared" is on, and its 100 random tries per pawn would stall a group this size. For friendly
		// raids only: per pawn, put on the warmest non-armor apparel its faction can make (tech level, allowed stuff)
		// wherever that replaces something colder, until the pawn is comfortable or six pieces went on. Armor and
		// locked apparel stay. Candidates come from vanilla's own apparel pair list, once per faction def.
		static readonly Dictionary<FactionDef, List<ThingStuffPair>> warmPairs = new();

		static void FriendlyRaidDressedForCold(IncidentParms parms, List<Pawn> pawns, bool debugTest, bool __result)
		{
			if (!__result || debugTest || pawns == null || parms?.target is not Map map || parms.faction == null
				|| parms.faction.HostileTo(Faction.OfPlayer)) return;
			float outdoor = map.mapTemperature.OutdoorTemp;
			if (outdoor > 5f) return;
			if (!warmPairs.TryGetValue(parms.faction.def, out var pairs))
			{
				pairs = new List<ThingStuffPair>();
				if (AccessTools.Field(typeof(PawnApparelGenerator), "allApparelPairs")?.GetValue(null) is List<ThingStuffPair> all)
					foreach (var pair in all)
					{
						var ap = pair.thing.apparel;
						if (ap == null || !ap.canBeGeneratedToSatisfyWarmth || ap.mechanitorApparel || ap.layers.Contains(ApparelLayerDefOf.Belt)
							|| pair.thing.techLevel > parms.faction.def.techLevel || pair.Commonality <= 0f || pair.InsulationCold <= 0f
							|| IsArmorApparel(pair.thing) || (pair.stuff != null && !parms.faction.def.CanUseStuffForApparel(pair.stuff))) continue;
						pairs.Add(pair);
					}
				pairs.SortByDescending(pair => pair.InsulationCold);
				if (pairs.Count > 300) pairs.RemoveRange(300, pairs.Count - 300);
				warmPairs[parms.faction.def] = pairs;
			}
			int dressed = 0;
			foreach (var pawn in pawns)
				if (DressForCold(pawn, pairs, outdoor)) dressed++;
			if (dressed > 0)
				Log.Message($"[Harmony3StrictCompat] Friendly raid ({parms.faction.Name}): {dressed} of {pawns.Count} pawns got warmer apparel for {outdoor:0} C");
		}

		static bool IsArmorApparel(ThingDef def) =>
			def.IsWithinCategory(ThingCategoryDefOf.ApparelArmor) || def.IsWithinCategory(ThingCategoryDefOf.ArmorHeadgear);

		static bool DressForCold(Pawn pawn, List<ThingStuffPair> pairs, float outdoor)
		{
			if (pawn?.apparel == null || pawn.Dead || !pawn.RaceProps.Humanlike) return false;
			int worn = 0;
			bool check = true;
			for (int i = 0; i < pairs.Count && worn < 6; i++)
			{
				if (check && pawn.GetStatValue(StatDefOf.ComfyTemperatureMin, true, -1) <= outdoor) break;
				check = false;
				var pair = pairs[i];
				if (!pair.thing.apparel.PawnCanWear(pawn) || !ApparelUtility.HasPartsToWear(pawn, pair.thing)) continue;
				float replaced = 0f;
				bool blocked = false;
				foreach (var have in pawn.apparel.WornApparel)
				{
					if (ApparelUtility.CanWearTogether(pair.thing, have.def, pawn.RaceProps.body)) continue;
					if (pawn.apparel.IsLocked(have) || IsArmorApparel(have.def)) { blocked = true; break; }
					replaced += have.GetStatValue(StatDefOf.Insulation_Cold);
				}
				if (blocked || replaced >= pair.InsulationCold) continue;
				var apparel = (Apparel)ThingMaker.MakeThing(pair.thing, pair.stuff);
				PawnGenerator.PostProcessGeneratedGear(apparel, pawn);
				pawn.apparel.Wear(apparel, false);
				worn++;
				check = true;
			}
			return worn > 0;
		}

		// ---- VFE Pirates warcasket foundry x Shelf Stack Logistics: welding ingredients ignore the pickup point -------
		// Shelf Stack Logistics moves a bill ingredient from a depot tile to the pickup point nearest the bench by
		// wrapping the vanilla JobDriver_DoBill toil that runs right after the next ingredient is taken from the queue
		// (JumpIfTargetInsideBillGiver). VFE Pirates' warcasket welding job has its own CollectIngredientsToils, a copy
		// of the vanilla one without that toil, so welders walked to the depot itself, often across the map. Insert a
		// toil after the extract toil and let Shelf's own postfix wrap it; Shelf never reads its __instance argument.
		// Probed 2026-11-21: every ingredient goes through the pickup point; the later ones are picked up in the same
		// tick they appear, because the welder already stands next to it.
		static Action<JobDriver_DoBill, Toil, Toil, TargetIndex, TargetIndex> shelfPickupHook;

		static void WeldShelfPickup(ref IEnumerable<Toil> __result, TargetIndex ingredientInd, TargetIndex billGiverInd) =>
			__result = WithShelfPickup(__result, ingredientInd, billGiverInd);

		static IEnumerable<Toil> WithShelfPickup(IEnumerable<Toil> toils, TargetIndex ingredientInd, TargetIndex billGiverInd)
		{
			bool first = true;
			foreach (var toil in toils)
			{
				yield return toil;
				if (!first) continue;
				first = false;
				var hook = new Toil { initAction = () => { } };
				shelfPickupHook(null, hook, toil, ingredientInd, billGiverInd);
				yield return hook;
			}
		}

		// ---- Stylish Dialogs: centre the panel, not the panel plus the storyteller --------------------------------
		// Personal tweak. Stylish Dialogs draws letters and node-tree dialogs as one window: the storyteller portrait
		// on the left, the text panel from x = portrait width - 28 to 12 px short of the right edge
		// (CollageLayout.Decoration, portrait width min(430, 0.42 * width)). The game centres that whole window, so the
		// panel sits about 195 px right of the screen centre. Shift the window left by half the difference between
		// the panel's left and right gaps; the portrait then hangs off the left of a centred panel. Only when the
		// dialog has a portrait (no portrait: the panel already fills the window). Since 2026-12-06 Stylish Dialogs sets
		// the window rect itself (DialogCollagePatch.Place, its size/offset setting) in a postfix that registers after
		// this one, so this postfix is ordered after it and shifts the rect Stylish chose.
		static MethodInfo sdGetDialog;
		static PropertyInfo sdPortrait, sdArt;

		static void SdCenterPanel(Window __instance)
		{
			var type = __instance.GetType();
			if (type != typeof(Dialog_NodeTree) && type != typeof(Dialog_NodeTreeWithFactionInfo)) return;
			var dialog = sdGetDialog.Invoke(null, [__instance]);
			if (sdArt.GetValue(sdPortrait.GetValue(dialog)) == null) return;
			float shift = Mathf.Round((Math.Min(430f, __instance.windowRect.width * 0.42f) - 28f - 12f) / 2f);
			__instance.windowRect.x = Math.Max(0f, __instance.windowRect.x - shift);
		}

		// ---- Smarter Visitors x Event Image Popup: "visitors are about to leave" has no picture --------------------
		// Event Image Popup only decorates a Dialog_NodeTree opened while a letter or an incident is in scope. Smarter
		// Visitors asks "they are afraid to leave (temperature ...), may they stay?" with a Dialog_MessageBox from a
		// lord trigger, so neither holds, while Hospitality's matching arrival question gets the visitor picture.
		// Rebuild that one message box (known by its third button, SV.WaitALittle) as a node tree with the same text
		// and buttons in the same order, and put a VisitorGroup incident frame in scope while the window is added, so
		// Event Image Popup's own prefix (it runs after this one) attaches the picture it uses for visitor groups.
		static object eipFrames;
		static Type eipFrameType;

		static bool SvLeaveDialogWithImage(ref Window window, out bool __state)
		{
			__state = false;
			if (window is not Dialog_MessageBox box || box.buttonCText.NullOrEmpty() || !"SV.WaitALittle".CanTranslate()
				|| box.buttonCText != "SV.WaitALittle".Translate().ToString()) return true;
			var incident = DefDatabase<IncidentDef>.GetNamedSilentFail("VisitorGroup");
			// Stylish Dialogs' "Notice" letters do not open by themselves: ask through a letter instead, sent with the
			// visitor incident in scope so Event Image Popup tags it with the visitor picture.
			if (VisitorQuestionLetter.AsLetter && svAskingLord is { } lord)
			{
				if (incident != null) PushEipFrame(incident);
				try { VisitorQuestionLetter.SendLeaving(box.title, box.text, lord); }
				finally { if (incident != null) eipFrames.GetType().GetMethod("Pop").Invoke(eipFrames, null); }
				return false;
			}
			if (incident == null) return true;
			var node = new DiaNode(box.text);
			foreach (var (label, action) in new[] { (box.buttonBText, box.buttonBAction), (box.buttonCText, box.buttonCAction), (box.buttonAText, box.buttonAAction) })
				if (!label.NullOrEmpty())
					node.options.Add(new DiaOption(label) { action = action, resolveTree = true });
			if (node.options.Count == 0) return true;
			window = new Dialog_NodeTree(node, true, false, box.title);
			PushEipFrame(incident);
			__state = true;
			return true;
		}

		static void PushEipFrame(IncidentDef incident)
		{
			var frame = Activator.CreateInstance(eipFrameType);
			AccessTools.Field(eipFrameType, "def").SetValue(frame, incident);
			AccessTools.Field(eipFrameType, "parms")?.SetValue(frame, new IncidentParms());
			eipFrames.GetType().GetMethod("Push").Invoke(eipFrames, new[] { frame });
		}

		static void SvLeaveDialogDone(bool __state)
		{
			if (__state) eipFrames.GetType().GetMethod("Pop").Invoke(eipFrames, null);
		}

		// ---- Hauler's Dream x Compositable Loadouts: loadout items not kept during surplus unload ---------------
		// HD keeps a pawn's loadout items out of "adopt all surplus" by reading CL's Item.Def and Item.Quantity. CL's
		// 1.7 Item holds several alternative defs (members: Defs, RepresentativeDef) and has no Def any more, so HD's
		// InitKeepApi logs "per-pawn loadout keep API ... did not fully resolve" and turns the shield off: HD may
		// unload what CL fetches again, in a loop. When only Item.Def is missing, switch the shield back on and count
		// every loadout item whose Defs include the def (an item with alternatives keeps each of them, the safe side).
		// HD's own warning still prints once at startup; the bridge logs right after it.
		static MethodInfo hdItemDefs;

		static void HdBridgeKeepApi(ref bool ___keepApiOk, MethodInfo ___loadoutGetter, MethodInfo ___itemsGetter,
			MethodInfo ___itemDefGetter, MethodInfo ___itemQtyGetter)
		{
			if (___keepApiOk || ___itemDefGetter != null || ___loadoutGetter == null || ___itemsGetter == null || ___itemQtyGetter == null) return;
			___keepApiOk = true;
			Log.Message("[Harmony3StrictCompat] Hauler's Dream: Compositable Loadouts keep API bridged to Item.Defs, loadout items are kept during surplus unload again");
		}

		static bool HdWantedUnits(ThingComp comp, ThingDef def, ref int __result, MethodInfo ___loadoutGetter,
			MethodInfo ___itemsGetter, MethodInfo ___itemDefGetter, MethodInfo ___itemQtyGetter)
		{
			if (___itemDefGetter != null) return true;   // HD resolved Item.Def itself: its own code runs
			__result = 0;
			if (___loadoutGetter.Invoke(comp, null) is not { } loadout || ___itemsGetter.Invoke(loadout, null) is not System.Collections.IEnumerable items)
				return false;
			foreach (var item in items)
				if (item != null && hdItemDefs.Invoke(item, null) is IEnumerable<ThingDef> defs && defs.Contains(def))
					__result += Math.Max((int)___itemQtyGetter.Invoke(item, null), 0);
			return false;
		}

		// ---- Prisoner Realism x Cleaning Area Relaunched: prisoner cleaning loop -----------------------------------
		// Prisoner Realism's JobGiver_CleanCell queues filth in the prisoner's room that lies in the Home area. Cleaning
		// Area Relaunched replaces the Clean job driver, and that driver skips every target outside its own Clean area.
		// With all targets skipped the job succeeds on its first tick and the giver hands out the same job again: the
		// prisoner stands still forever. Seen with Miriam: dirt under a 2-tile door (hidden by the door sprite) in Home
		// but not in Clean. Only queue filth that the driver will actually clean.
		static Func<Map, Area> carCleanArea;

		static void PrCleanOnlyInCleanArea(Thing t, ref bool __result)
		{
			if (__result && carCleanArea(t.Map) is { } area && !area[t.Position]) __result = false;
		}

		// ---- Hunt For Me: released animals hunt themselves ------------------------------------------------------
		// HFM's think tree (Animal_PreWander) only checks that HuntingTraining is learned, not the faction, and a
		// released animal keeps its training. Its supervised mode (the default) picks prey from the player's Hunt
		// designations with no "prey is not me" check, so a released hydra marked for hunting got a HuntTrained job
		// on itself and bit itself down. Vanilla never lets a Hunt designation sit on a player animal, so allowing
		// only player animals to run the job giver also rules out self-prey. HFM's own gizmo and pack logic already
		// assume player animals (Pawn_MindState patch checks Faction.OfPlayer).
		static bool HfmPlayerAnimalsOnly(Pawn pawn) => pawn?.Faction == Faction.OfPlayer;

		// ---- Common Sense: clean-before-eating crashes when the filth vanishes -----------------------------------
		// Utility.CleanFilthToil's init and tick actions read the target filth's def, Position and Map with no check.
		// When another pawn cleans that filth first (or it is destroyed otherwise), the next tick null-refs on its Map
		// and the whole eating job ends with an error. Every other caller adds JumpIfDespawnedOrNullOrForbidden; the
		// tool-user ingest path (JobDriver_PrepareToIngestToils_ToolUser) does not. Move on to the next toil (the
		// next filth in the queue, then the meal) when the target is gone.
		static bool CsFilthGone(Toil ___toil, TargetIndex ___Ind)
		{
			var actor = ___toil?.actor;
			if (actor?.jobs?.curJob == null || actor.jobs.curJob.GetTarget(___Ind).Thing is Filth { Spawned: true }) return true;
			actor.jobs.curDriver.ReadyForNextToil();
			return false;
		}

		// ---- Vanilla: label of an emptied minified thing --------------------------------------------------------
		// MinifiedThing.LabelNoCount returns InnerThing.LabelNoCount, but InnerThing is null once the contents were
		// installed (a HaulToContainer delivering a minified building into its frame). JobDriver_HaulToContainer.
		// GetReport reads that label, so anything asking for the job report then null-refs: Modern Needs Tab's
		// EndCurrentJob prefix did, and turned its job-history capture off for the session. Use the def's label.
		static bool EmptyMinifiedLabel(MinifiedThing __instance, ref string __result)
		{
			if (__instance.InnerThing != null) return true;
			__result = __instance.def.label;
			return false;
		}

		// CompShuttle.CompTick (every 600 ticks) throws out any contained pawn whose despawnedTick is older than 60000
		// and calls Notify_PawnLost(LeftVoluntarily) on its lord. The field means "last time this pawn left a map",
		// not "time spent in the shuttle": quest escorts and bestowers are redressed world pawns who may have visited
		// the colony years earlier, so they are evicted on the first check after landing, drop out of the escort lord,
		// walk off the map as lordless non-colonists, and the shuttle then waits forever for them after the ceremony
		// (the loop also removes while indexing ContainedPawns, so it hits every other pawn). Start the clock when
		// the pawn enters the transporter, which is what the one-day eviction was written for.
		static void ShuttleClockStartsAtBoarding(Thing t)
		{
			if (t is Pawn pawn) pawn.despawnedTick = Find.TickManager.TicksGame;
		}

		// ---- TD Enhancement Pack skill gain arrows on the UI Rethemed colonist card ------------------------------
		// Personal tweak: TD only transpiles the arrow into vanilla SkillUI.DrawSkill, which the card does not use. Its
		// recording in SkillRecord.Learn runs regardless, so call TD's drawer for each card row. It draws at
		// x = levelLabelWidth + 70 in the current group: -70 inside a group over the bar's right end puts it at the origin.
		// UIR's "level number on the left" setting (on by default) runs the bar to the cell's right edge (4 px margin);
		// with it off, the 20 px level number and its 2 px margin sit at the right end and the arrow goes just before them.
		static Action<SkillRecord, Rect, float> tdLearningArrow;
		static FieldInfo uirCardSettings, uirSkillLevelLeft;

		static void UirCardSkillArrow(Rect cell, SkillRecord skill)
		{
			const float size = 14f;
			bool levelLeft = uirSkillLevelLeft != null && uirCardSettings?.GetValue(null) is { } settings && (bool)uirSkillLevelLeft.GetValue(settings);
			float right = levelLeft ? 2f : 22f;
			Widgets.BeginGroup(new Rect(cell.xMax - right - size, Mathf.Round(cell.center.y - size / 2f), size, size));
			tdLearningArrow(skill, new Rect(0f, 0f, size, size), -70f);
			Widgets.EndGroup();
		}

		// ---- Level Up!: no skill announcements for pawns that are not in play ------------------------------------
		// Level Up announces any IsFreeColonist pawn whose skill level moves. At conception Better Gene Inheritance
		// generates a throwaway player-faction Colonist, AddGene()s the rolled hybrid genes onto it and destroys it, so its
		// gene aptitudes popped "Baby reached level 9 in Animals!" with the pregnancy letter. Skips both Level Up hooks (the third
		// argument of each is the pawn) unless the pawn is on a map (held or carried counts) or in a caravan.
		static bool LevelUpOnlyPresentPawns(Pawn __2) => __2 == null || __2.SpawnedOrAnyParentSpawned || __2.IsCaravanMember();

		// Same throwaway pawn, VPE side: when the rolled genes include an innate psylink gene (VRE Archon's
		// VRE_InnatePsylink), VPE's Hediff_PsycastAbilities.ChangeLevel(int, bool) posts "Psylink level gained: Baby <name>"
		// for it (player faction, so ShouldSendNotificationAbout passes). Seen 2026-11-26 on an Archon raid: a pregnant
		// raider's conception made "Baby Boo". Drops the letter, not the level, for pawns not in play by the same test.
		static void VpePsylinkLetterOnlyPresentPawns(Hediff __instance, ref bool sendLetter)
		{
			if (sendLetter && __instance.pawn is { } pawn && !pawn.SpawnedOrAnyParentSpawned && !pawn.IsCaravanMember())
				sendLetter = false;
		}

		// Too Many Mods' "random path on first psylink" postfix on Hediff_PsycastAbilities.InitializeFromPsylink posts its
		// own "Psylink level gained" letter, past the prefix above. GameComponent_PawnDuplicator.Duplicate copies the
		// psylink onto the new pawn while it still has the original's faction and is not spawned; the duplicator obelisk
		// makes it hostile only afterwards, so every hostile copy of a psycaster posted the letter (2026-12-03). Both
		// ShouldSendNotificationAbout calls in that postfix also ask for a pawn in play, by the same test.
		static IEnumerable<CodeInstruction> TmmFirstPsylinkLetterOnlyPresentPawns(IEnumerable<CodeInstruction> instructions)
		{
			var shouldSend = AccessTools.Method(typeof(PawnUtility), nameof(PawnUtility.ShouldSendNotificationAbout));
			int swapped = 0;
			foreach (var ins in instructions)
			{
				if (ins.Calls(shouldSend))
				{
					ins.operand = AccessTools.Method(typeof(Harmony3StrictCompatMod), nameof(NotifyAboutPresentPawn));
					swapped++;
				}
				yield return ins;
			}
			if (swapped != 2)
				Log.Error($"[Harmony3StrictCompat] TMM first psylink postfix: expected two ShouldSendNotificationAbout calls, replaced {swapped}");
		}

		static bool NotifyAboutPresentPawn(Pawn pawn) =>
			PawnUtility.ShouldSendNotificationAbout(pawn) && (pawn.SpawnedOrAnyParentSpawned || pawn.IsCaravanMember());

		// ---- Genderbending Corrupted Obelisk: no "duplicate" relation with a hostile copy -------------------------
		// GCO's postfix on GameComponent_PawnDuplicator.Duplicate gives the original and every copy a blood-family
		// "duplicate" relation (GCO_Duplicate*, one of five, seeded per pawn). Duplicate runs before
		// AnomalyUtility.TryDuplicatePawn sets the Entities faction, so the copies an attacked duplicator obelisk sends
		// to kill the colony are family too: killing one gave its original "my duplicate died" -15 and -50/-80 opinion
		// of the colonist who shot it (2026-12-03). A copy that did not stay in the original's faction loses the
		// relation, both directions, with the original and its other copies.
		static void GcoNoDuplicateRelationForHostileClone(Pawn originalPawn, Pawn duplicatePawn)
		{
			if (duplicatePawn?.relations == null || duplicatePawn.Faction == originalPawn.Faction) return;
			foreach (var relation in duplicatePawn.relations.DirectRelations.ToList())
				if (relation.def.defName.StartsWith("GCO_Duplicate"))
				{
					duplicatePawn.relations.TryRemoveDirectRelation(relation.def, relation.otherPawn);
					relation.otherPawn.relations.TryRemoveDirectRelation(relation.def, duplicatePawn);
				}
		}

		// ---- Legendary Boss: no enemy health bar on the colony's captives -----------------------------------------
		// EnemyHealthBarManager calls a pawn an enemy when its faction is hostile to the player, prisoner or not, and shows
		// the bar while any colonist "targets" it, which includes a leftover mindState.enemyTarget that nothing clears once
		// the fight is over. A captured hostile obelisk duplicate (faction Entities) kept the red bar in its prison bed
		// because a colonist at a scanner still had it as enemyTarget (2026-12-03). A pawn held by the colony gets no bar
		// unless it is hostile itself (prison break, berserk).
		static bool LegendaryBossNoBarForCaptives(Pawn pawn, ref bool __result)
		{
			if (pawn?.HostFaction != Faction.OfPlayer || pawn.HostileTo(Faction.OfPlayer)) return true;
			__result = false;
			return false;
		}

		// ---- Hediff message comps without message text ----------------------------------------------------------
		// HediffComp_MessageBase.Message posts Props.message unconditionally. [FSF] Advanced Bionics Expansion adds a
		// HediffCompProperties_RemoveIfOtherHediff without <message> to vanilla BrainShock (EMP shield implant), so an
		// EMP hit posts a null message; Block Unwanted Minutiae's ContainsMessage then throws on the null dictionary
		// key, every tick until the hediff is gone. Skips posting when the comp has no message text.
		static bool HediffMessageNeedsText(HediffComp __instance) =>
			__instance.props is not HediffCompProperties_MessageBase props || !props.message.NullOrEmpty();

		// ---- Kanban Stockpile Continue: remove-excess HasJobOnThing and JobOnThing out of sync -------------------
		// HasJobOnThing only asks "is there excess, and does any storage accept it"; JobOnThing also clamps the count to
		// the room left under the destination's own Kanban max stack size and gives up on an SSL excess that cannot move
		// whole. A capped vending machine or fridge already at its cap then yields a null job and vanilla logs "provided
		// target but yielded no actual job" (cheese, 2026-11-18). HasJobOnThing now also requires JobOnThing to build a
		// job. The probe has no lasting effect: Hauler's Dream's HaulToCellStorageJob postfix only clamps the count (it
		// commits at reservation time), and Kanban's OnExcessRemoved event is held back while probing.
		[ThreadStatic] static bool ksProbing;

		static void KsRemoveExcessHasRealJob(WorkGiver_Scanner __instance, Pawn pawn, Thing t, bool forced, ref bool __result)
		{
			if (!__result || ksProbing) return;
			ksProbing = true;
			try { __result = __instance.JobOnThing(pawn, t, forced) != null; }
			finally { ksProbing = false; }
		}

		static bool KsNoEventWhileProbing() => !ksProbing;

		// ---- VEF tesla chain fire (Alpha Armoury "tesla coil" trait) -------------------------------------------
		// TeslaChainingProps.addFire makes TeslaProjectile.Impact spawn a Fire and AttachTo every hit thing with a
		// CompAttachBase, skipping vanilla's ignition rules: mechanoids (Flammability 0) burn, and every chain hit adds
		// another fire to an already burning target (3 on one Siegebreaker). The trait itself promises to stun mechs and
		// burn organics. The AttachTo call now goes through vanilla's CanEverAttachFire / HasAttachment(Fire) checks; a
		// fire that may not attach is removed again right after VEF spawned it.
		static IEnumerable<CodeInstruction> TeslaFireVanillaRulesTranspiler(IEnumerable<CodeInstruction> instructions)
		{
			var attachTo = AccessTools.Method(typeof(AttachableThing), nameof(AttachableThing.AttachTo));
			int replaced = 0;
			foreach (var code in instructions)
			{
				if (code.Calls(attachTo))
				{
					code.opcode = OpCodes.Call;
					code.operand = AccessTools.Method(typeof(Harmony3StrictCompatMod), nameof(TeslaAttachFireIfAllowed));
					replaced++;
				}
				yield return code;
			}
			if (replaced != 1)
				Log.Error($"[Harmony3StrictCompat] VEF TeslaProjectile.Impact has {replaced} AttachTo calls (expected 1): its mod updated, redo the tesla fire fix");
		}

		static void TeslaAttachFireIfAllowed(AttachableThing fire, Thing target)
		{
			if (target.CanEverAttachFire() && !target.HasAttachment(ThingDefOf.Fire))
				fire.AttachTo(target);
			else if (!fire.Destroyed)
				fire.Destroy();
		}

		// ---- Monument quests: VE pipes count as conduits ---------------------------------------------------------
		// Personal tweak: the monument marker lets only power conduits share its footprint or sit next to it (placement:
		// "Cannot place monument over ...", "Monument adjacent to ...") and stay on its floor once built (otherwise the
		// monument is destroyed after a day). VE Framework pipes (helixien, astrofuel, uranium, ...) are the same kind of
		// non-edifice conduit-layer building, visible and hidden alike, so every isPowerConduit read in those two methods
		// also accepts a non-edifice PipeSystem.Building_Pipe.
		static Type vefPipeClass;
		static HashSet<BuildingProperties> vefPipeProps;

		static IEnumerable<CodeInstruction> MonumentPipesLikeConduitsTranspiler(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
		{
			var conduitField = AccessTools.Field(typeof(BuildingProperties), nameof(BuildingProperties.isPowerConduit));
			int replaced = 0;
			foreach (var code in instructions)
			{
				if (code.LoadsField(conduitField))
				{
					code.opcode = OpCodes.Call;
					code.operand = AccessTools.Method(typeof(Harmony3StrictCompatMod), nameof(ConduitOrVefPipe));
					replaced++;
				}
				yield return code;
			}
			if (replaced == 0)
				Log.Error($"[Harmony3StrictCompat] {__originalMethod.DeclaringType.Name}.{__originalMethod.Name} no longer reads isPowerConduit: the game updated, redo the monument pipe tweak");
		}

		static bool ConduitOrVefPipe(BuildingProperties building)
		{
			if (building == null) return false;
			if (building.isPowerConduit) return true;
			vefPipeProps ??= DefDatabase<ThingDef>.AllDefs
				.Where(d => d.building != null && !d.building.isEdifice && d.thingClass != null && vefPipeClass.IsAssignableFrom(d.thingClass))
				.Select(d => d.building).ToHashSet();
			return vefPipeProps.Contains(building);
		}

		// ---- VQE Ancients: name the pneumatic capsule's contents in its arrival message ---------------------------
		// Personal tweak: Deliver sends the message before it builds the local list of things to place, and pawns haul
		// them away quickly. Drops that message and sends it after the list is built, just before the placing loop.
		static IEnumerable<CodeInstruction> VqeaCapsuleContentsTranspiler(IEnumerable<CodeInstruction> instructions)
		{
			var codes = instructions.ToList();
			var getEnumerator = AccessTools.Method(typeof(List<Thing>), nameof(List<Thing>.GetEnumerator));
			int message = codes.FindIndex(c => c.operand is MethodInfo { Name: nameof(Messages.Message) } m && m.DeclaringType == typeof(Messages));
			int loop = codes.FindIndex(c => c.Calls(getEnumerator));
			if (message < 0 || loop < 1 || !codes[loop - 1].IsLdloc())
			{
				Log.Error("[Harmony3StrictCompat] VQE Ancients Deliver no longer has the expected message or loop: its mod updated, remove or redo this tweak");
				return codes;
			}
			var inserted = new List<CodeInstruction>
			{
				new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(codes[loop - 1]).MoveBlocksFrom(codes[loop - 1]),
				new CodeInstruction(codes[loop - 1].opcode, codes[loop - 1].operand),
				CodeInstruction.Call(typeof(Harmony3StrictCompatMod), nameof(VqeaCapsuleMessage)),
			};
			codes.InsertRange(loop - 1, inserted);
			var call = codes[message];
			var pops = ((MethodInfo)call.operand).GetParameters().Select(_ => new CodeInstruction(OpCodes.Pop)).ToList();
			pops[0].MoveLabelsFrom(call).MoveBlocksFrom(call);
			codes.RemoveAt(message);
			codes.InsertRange(message, pops);
			return codes;
		}

		static void VqeaCapsuleMessage(Building port, List<Thing> things)
		{
			const int maxKinds = 6;
			string text = "VQEA_PneumaticCapsuleArrived".Translate();
			var kinds = things.GroupBy(t => (t.def, t.Stuff))
				.Select(g => (g.Key.def, g.Key.Stuff, count: g.Sum(t => t.stackCount)))
				.OrderByDescending(k => k.count).ToList();
			if (kinds.Count > 0)
			{
				text = text.TrimEnd('.') + ": " + string.Join(", ", kinds.Take(maxKinds).Select(k => GenLabel.ThingLabel(k.def, k.Stuff, k.count)));
				if (kinds.Count > maxKinds)
					text += $" +{kinds.Count - maxKinds}";
			}
			Messages.Message(text, port, MessageTypeDefOf.PositiveEvent);
		}

		// ---- Range ring for turrets whose gun has no Verb_Shoot / Verb_Spray ----------------------------------
		// Vanilla PlaceWorker_ShowTurretRadius takes the first verb that is Verb_Shoot or a Verb_Spray and null-refs
		// every frame while placing when there is none, e.g. Verb_ShootBeam (Rimsenal Security incinerator and graser
		// turrets; LocalTweaks gives those the placeworker). Such guns draw the ring of their first ranged verb instead;
		// everything vanilla handles runs the original.
		static bool TurretRadiusAnyVerb(BuildableDef checkingDef, IntVec3 loc, ref AcceptanceReport __result)
		{
			var verbs = (checkingDef as ThingDef)?.building?.turretGunDef?.Verbs;
			if (verbs == null || verbs.Any(v => v.verbClass == typeof(Verb_Shoot) || typeof(Verb_Spray).IsAssignableFrom(v.verbClass)))
				return true;
			var verb = verbs.FirstOrDefault(v => v.range > 0f);
			if (verb != null)
			{
				GenDraw.DrawRadiusRing(loc, verb.range);
				if (verb.minRange > 0f)
					GenDraw.DrawRadiusRing(loc, verb.minRange);
			}
			__result = true;
			return false;
		}

		// ---- Alpha Books: ruined and burned books crumble after reading ----------------------------------------
		// Their defs ask for BookReadResult_DestroyBook, but Alpha Books 1.6+ runs read results only inside its own
		// ABooks_Reading job, which only its Book_NotAutoReadable classes start. Ruined and burned books are plain
		// Book, so colonists read them with vanilla JobDriver_Reading and drop or store them afterwards (the 1.5 DLL
		// had a postfix on JobDriver_Reading.ReadBook for this; 1.6 dropped it). A read of a book in Alpha Books'
		// ruinedBooks set that ends Succeeded (full duration, recreation or learning need full) now destroys it in the
		// driver's finalizer, before vanilla hands out the haul-to-storage job. Interrupted reads keep the book.
		// Skipped when Alpha Books ships its own ReadBook patch again.
		static FieldInfo abRuinedBooks;
		static AccessTools.FieldRef<JobDriver, Func<JobCondition, Job>> jobFinalizer;

		static void AbRuinedBookCrumbles(JobDriver_Reading __instance)
		{
			var book = __instance.Book;
			if (book == null || !(abRuinedBooks.GetValue(null) is HashSet<ThingDef> ruined) || !ruined.Contains(book.def))
				return;
			var vanilla = jobFinalizer(__instance);
			jobFinalizer(__instance) = condition =>
			{
				if (condition == JobCondition.Succeeded && __instance.IsReading && !book.Destroyed)
				{
					book.Destroy();
					return null;
				}
				return vanilla?.Invoke(condition);
			};
		}

		// Living Bonds' "read book together" (JobDriver_FamilyReading) is a third reading driver: the initiator carries
		// the book to a seat, reads for 2000 ticks and places it in the cell. A ruined book was left on the floor.
		// The job's B target is the book only for the initiator; a job that ends Succeeded has run the whole read.
		static void AbFamilyReadBookCrumbles(JobDriver __instance)
		{
			if (!(__instance.job.GetTarget(TargetIndex.B).Thing is Book book)
				|| !(abRuinedBooks.GetValue(null) is HashSet<ThingDef> ruined) || !ruined.Contains(book.def))
				return;
			__instance.AddFinishAction(condition =>
			{
				if (condition == JobCondition.Succeeded && !book.Destroyed)
					book.Destroy();
			});
		}

		// ---- Alpha Books: ruined and burned books can be ticked in reading policies -----------------------------
		// Alpha Books hides every ABooks_* def from the reading policy dialog (its postfix on PolicyGlobalFilter), which
		// is right for its single-use books: they are Book_NotAutoReadable and never read on their own. Ruined and
		// burned books are plain Book that colonists are meant to read for recreation, and vanilla only picks a book
		// its reader's policy allows (BookUtility.IsValidBook). A policy that lost those two defs ("Allow all" only
		// restores what the dialog shows; a save older than the mod never had them) could not get them back, so the
		// books sat on the shelves unread. The two defs are added back to the list the dialog shows.
		static void AbRuinedBooksInReadingPolicy(ThingFilter __result)
		{
			if (__result == null || !(abRuinedBooks.GetValue(null) is HashSet<ThingDef> ruined))
				return;
			foreach (var def in ruined)
				__result.SetAllow(def, true);
		}

		// ---- Alpha Books: ruined and burned books share the random pick with novels ------------------------------
		// BookUtility.TryGetRandomBookToRead picks at random among the valid books that "provide an outcome" for the
		// reader and only falls back to the others when there are none. A novel always provides one; the ruined books'
		// doer (ReadingOutcomeDoer_Text) never does, so one readable novel on the map kept every ruined book unread.
		// The picker's only ProvidesOutcome call is swapped for one that also counts a book in Alpha Books' ruinedBooks
		// set. Reading policy, quality range and forbidden checks still apply (IsValidBook runs first).
		static IEnumerable<CodeInstruction> AbRuinedBooksInRandomPoolTranspiler(IEnumerable<CodeInstruction> instructions)
		{
			var providesOutcome = AccessTools.Method(typeof(Book), nameof(Book.ProvidesOutcome));
			int replaced = 0;
			foreach (var code in instructions)
			{
				if (code.Calls(providesOutcome))
				{
					code.opcode = OpCodes.Call;
					code.operand = AccessTools.Method(typeof(Harmony3StrictCompatMod), nameof(ProvidesOutcomeOrRuined));
					replaced++;
				}
				yield return code;
			}
			if (replaced != 1)
				Log.Error($"[Harmony3StrictCompat] BookUtility.TryGetRandomBookToRead calls Book.ProvidesOutcome {replaced} times, expected 1: the game updated, redo the ruined book pick fix");
		}

		static bool ProvidesOutcomeOrRuined(Book book, Pawn reader)
		{
			return book.ProvidesOutcome(reader) || (abRuinedBooks.GetValue(null) is HashSet<ThingDef> ruined && ruined.Contains(book.def));
		}

		// ---- Vanilla: "Read now" is dropped at once on a forbidden book or outside recreation time ----------------
		// The pawn picks the book up, carries it to a seat, and the read toil ends the job within a few ticks, so the
		// book is dropped (seen 2026-11-15 on Alpha Books' ruined library site):
		// - the float menu does not check forbidden, and the toil's FailOnDestroyedNullOrForbidden fires (the library
		//   loot spawns forbidden). Vanilla's Equip and Wear orders unforbid their item; an ordered read does too.
		// - JoyUtility.JoyTickCheckEnd ends any reading job InterruptForced when the pawn's schedule slot disallows
		//   recreation (Work) unless job.ignoreJoyTimeAssignment, which "Read now" never sets. Vanilla sets it for
		//   other jobs it starts outside recreation time (meditating in bed, visiting the sick); an ordered read now too.
		// Postfix on Notify_Starting of vanilla JobDriver_Reading and Alpha Books' JobDriver_ReadAlphaBook.
		static void OrderedReadUnforbidsBook(JobDriver __instance)
		{
			if (!__instance.job.playerForced || __instance.job.targetA.Thing is not Book book)
				return;
			book.SetForbidden(false, warnOnFail: false);
			__instance.job.ignoreJoyTimeAssignment = true;
		}

		// Vanilla bug: CanGenerateFrom checks options against the whole point total, but ChoosePawnGenOptionsByPoints
		// caps each pawn at MaxPawnCost (the faction curve). A group whose every option costs more than that cap
		// passes the gate and yields no pawns, e.g. VFE Pirates' melee-only Junker Hussar group below ~5800 points:
		// the quest "raid of roughly this size:" preview comes out blank. Reject such groups so another one is rolled.
		// Vanilla (seen with RimPacts defend waves): PawnRelationWorker_Sibling.CreateRelation generates the missing
		// parents of the existing sibling and then reads other.GetMother().story; when no mother is found afterwards it
		// throws a NullReferenceException, PawnGenerator rethrows and the whole pawn group fails. RimPacts' defend
		// mission retried every few seconds (20 s freezes, the wave never came). Swallow that exception: the new pawn
		// just gets no sibling. Logs what the parents looked like, once per pair, to find the real cause.
		static Exception SiblingRelationGuard(Exception __exception, Pawn generated, Pawn other)
		{
			if (__exception is not NullReferenceException) return __exception;
			static string Who(Pawn p) => p == null ? "none"
				: $"{p.LabelShort} ({p.def?.defName}, {p.kindDef?.defName}, {p.genes?.Xenotype?.defName ?? "no xenotype"}, {p.gender}, story {(p.story == null ? "null" : "ok")}, {p.Faction?.Name ?? "no faction"})";
			Log.WarningOnce($"[Harmony3StrictCompat] vanilla sibling relation failed and was skipped: new pawn {Who(generated)}, existing sibling {Who(other)}, its mother {Who(other?.GetMother())}, its father {Who(other?.GetFather())}. {__exception.Message}",
				(generated?.thingIDNumber ?? 0) ^ (other?.thingIDNumber ?? 0) ^ 0x5B1B);
			return null;
		}

		static void NormalGroupYieldsPawns(PawnGroupMakerParms parms, PawnGroupMaker groupMaker, ref bool __result)
		{
			if (!__result || parms.faction == null || groupMaker.kindDef.Worker.GetType() != typeof(PawnGroupKindWorker_Normal))
				return;
			__result = PawnGroupMakerUtility.GetOptions(parms, parms.faction.def, groupMaker.options, parms.points, parms.points, null)
				.Any(o => PawnGroupMakerUtility.PawnGenOptionValid(o.Option, parms));
		}

		// ---- Skilled Refueling: normal and atomic refuel jobs share one cached iterator field ---------------------
		// GetRefuelDuration caches the "<>4__this" FieldInfo from whichever iterator runs first, but JobDriver_Refuel and
		// JobDriver_RefuelAtomic have separate iterator classes, so the other job's GetValue throws ArgumentException.
		// It also casts to JobDriver_Refuel only, so atomic refuels never get the skill speed. Refresh the cache for the
		// current iterator and let its code handle normal refuels. Atomic refuels get the skill speed without the
		// per-stack scaling: fuel targets are still in a queue when the toils are built, so no single stack exists yet.
		static FieldInfo srOwnerField;
		static Func<Pawn, float> srRefuelSpeed;

		static bool SrRefuelDuration(object instance, ref int __result)
		{
			var owner = AccessTools.Field(instance.GetType(), "<>4__this");
			if (owner?.GetValue(instance) is JobDriver_RefuelAtomic atomic)
			{
				float speed = srRefuelSpeed(atomic.pawn);
				__result = speed > 0f ? Mathf.CeilToInt(240f / speed) : 240;
				return false;
			}
			srOwnerField.SetValue(null, owner);
			return true;
		}

		// ---- Better Workbench Management: bill options overlap the Ideology style button -------------------------
		// Personal tweak: BWM's previous/next bill arrows sit at inRect.yMin + 4 and overlap the top of the ingredient
		// filter by a few pixels. inRect is only used for that rect, so shift it 7 px up.
		static void BwmNavArrowsUp(ref Rect inRect) => inRect.y -= 7f;

		// BWM draws its block (output filter, count away, restrict workbench) in the bill dialog's left column at
		// inRect.height - 50 - 100, about 99 px tall, so it ends ~51 px above the bottom. Vanilla puts the "Use global
		// style" dropdown (or "No styles available") at height - 90 .. -60 in the same column when Ideology is in classic
		// mode and the recipe makes a thing; Style Change Anytime draws its own dropdown in the same spot for every
		// recipe that makes a thing, classic or not. "Restrict workbench" sits on top of it. Lift BWM's block by 50 px
		// whenever Ideology is active and the recipe makes a thing (offset 100 becomes 150).
		internal static readonly AccessTools.FieldRef<Dialog_BillConfig, Bill_Production> BillOf =
			AccessTools.FieldRefAccess<Dialog_BillConfig, Bill_Production>("bill");

		static float BwmBottomOffset(Dialog_BillConfig dialog) =>
			ModsConfig.IdeologyActive && BillOf(dialog)?.recipe?.ProducedThingDef != null ? 150f : 100f;

		static IEnumerable<CodeInstruction> BwmClearStyleButton(IEnumerable<CodeInstruction> instructions)
		{
			var list = instructions.ToList();
			int hits = 0;
			for (int i = 2; i < list.Count; i++)
				if (list[i].opcode == OpCodes.Ldc_R4 && list[i].operand is float f && f == 100f
					&& list[i - 1].opcode == OpCodes.Sub && list[i - 2].opcode == OpCodes.Ldc_R4 && list[i - 2].operand is float g && g == 50f)
				{
					list[i] = new CodeInstruction(OpCodes.Ldarg_0).WithLabels(list[i].labels).WithBlocks(list[i].blocks);
					list.Insert(i + 1, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Harmony3StrictCompatMod), nameof(BwmBottomOffset))));
					hits++;
				}
			if (hits != 1)
				Log.Error($"[Harmony3StrictCompat] BWM style-button overlap: expected 1 `height - 50 - 100`, found {hits}");
			return list;
		}

		// ---- Mod Settings Framework: slider settings only reach the first matching node ---------------------------
		// PatchOperationSliderFloat/Int.ApplyWorker write the slider value with xml.SelectSingleNode(xpath), so an xpath
		// that matches several nodes only changes the first. ReBuild: Doors and Corners' "Grate tile speed penalty"
		// targets `TerrainDef[@Name="RB_TileGrateMetalBase" or defName="RB_SterileGrateTile"]/pathCost`: the metal grate
		// base got the slider value, the sterile grate tile kept pathCost 10 (57% walk speed). After the original runs,
		// copy the first node's new value to every other match. Skipped when the option would not run (CanRun false or
		// no settings container), exactly when the original leaves the first node alone.
		static void MsfSliderAllNodes(PatchOperation __instance, System.Xml.XmlDocument xml)
		{
			var type = __instance.GetType();
			if (AccessTools.Method(type, "CanRun")?.Invoke(__instance, null) is not true
				|| AccessTools.PropertyGetter(type, "SettingsContainer")?.Invoke(__instance, null) == null
				|| AccessTools.Field(type, "xpath")?.GetValue(__instance) is not string xpath)
				return;
			var nodes = xml.SelectNodes(xpath);
			if (nodes == null || nodes.Count < 2) return;
			for (int i = 1; i < nodes.Count; i++)
				nodes[i].InnerText = nodes[0].InnerText;
		}

		// ---- Loadout Compositing x Better Workbench Management: "count away" option missing -----------------------
		// BWM's bill dialog shows the "count pawns away / on caravan" checkbox only when repeatMode == TargetCount.
		// Loadout Compositing transpiles BillConfig_DoWindowContents_Patch.DrawFilters so its per-tag mode gets it too,
		// matching `ldloc.0; ldfld repeatMode; ldsfld TargetCount; bne.un`. The BWM 1.7 Waylith build of 2026-11-03 is a
		// Debug build that compiles the test to `...; ceq; br.s`, so the match fails ("Error in transpiler ... off map")
		// and per-tag bills lose the option. Swap the `ldfld; ldsfld; ceq` for LC's own ShouldCountAway(bill). With no
		// ceq form (a Release build again) LC's own transpiler runs unchanged.
		// The swap keeps BWM's output filter button for per-tag bills; the "Count when away" checkbox that comes back
		// with it is wrong for them and is greyed out by CountAwayNotForPerTag.
		static MethodInfo lcCountAway;
		static bool LcBwmCountAway(IEnumerable<CodeInstruction> instructions, ref IEnumerable<CodeInstruction> __result)
		{
			var repeatMode = AccessTools.Field(typeof(Bill_Production), nameof(Bill_Production.repeatMode));
			var targetCount = AccessTools.Field(typeof(BillRepeatModeDefOf), nameof(BillRepeatModeDefOf.TargetCount));
			var list = instructions.ToList();
			int hits = 0;
			for (int i = 1; i + 2 < list.Count; i++)
				if (list[i - 1].opcode == OpCodes.Ldloc_0 && list[i].LoadsField(repeatMode) && list[i + 1].LoadsField(targetCount) && list[i + 2].opcode == OpCodes.Ceq)
				{
					list[i] = new CodeInstruction(OpCodes.Call, lcCountAway).WithLabels(list[i].labels).WithBlocks(list[i].blocks);
					list.RemoveRange(i + 1, 2);
					hits++;
				}
			if (hits == 0) return true;
			if (hits != 1) Log.Error($"[Harmony3StrictCompat] Loadout Compositing x BWM count-away: expected 1 repeatMode test, patched {hits}");
			__result = list;
			return false;
		}

		// ---- Loading Progress: race in its startup-impact profiler ----------------------------------------------
		// ModInfoList.GetModInfoFor does Dictionary.TryGetValue then Add with no lock, and is called from the parallel
		// per-mod XML loading. Two threads for the same mod both miss and both Add: "Could not load defs for mod
		// Ludeon.RimWorld.Anomaly: An item with the same key has already been added", so that mod's defs are skipped.
		// 2026-11-03 it hit Anomaly; a recipe then referenced a missing Anomaly item, RecipeDefGenerator null-reffed,
		// the game reset ModsConfig.xml to Core + DLC and reloaded with thousands of errors. Serialize the call.
		static void LpLockEnter(object __instance, out bool __state)
		{
			__state = false;
			System.Threading.Monitor.Enter(__instance, ref __state);
		}

		static void LpLockExit(object __instance, bool __state)
		{
			if (__state) System.Threading.Monitor.Exit(__instance);
		}

		// ---- Biomes! Caverns (Caveworld Flora Unleashed): wild fungus colonies never regrow ---------------------
		// A Mycelium counts its fruiting bodies in actualSize and only grows new ones (GenCaveFungusReproduction.
		// TryGrowMycelium) while actualSize < desiredSize. Mycelium.NotifyPlantRemoved should lower the count, but nothing
		// calls it (1.5, 1.6 and 1.7 builds alike), so a colony that once filled up stays "full" with no mushrooms forever
		// (13 of 22 colonies in "The Robracam Treaty fix teh shrooms", 2026-11-03). Decrement on each fruiting body
		// despawn (harvest, rot, fire all go through Plant.DeSpawn), floored at 0: the mod's own method would destroy the
		// colony at 0, so harvesting every mushroom would wipe it. FinalizeInit resets every count to the live bodies.
		static Type cfuFruit;
		static AccessTools.FieldRef<object, object> cfuMyceliumOf;
		static AccessTools.FieldRef<object, int> cfuActualSize;

		static void CfuFruitRemoved(Plant __instance)
		{
			if (!cfuFruit.IsInstanceOfType(__instance) || cfuMyceliumOf(__instance) is not Thing myc || myc.Destroyed) return;
			ref int size = ref cfuActualSize(myc);
			if (size > 0) size--;
		}

		static void CfuRecountColonies()
		{
			int fixedCount = 0;
			foreach (var map in Find.Maps)
			{
				var live = new Dictionary<Thing, int>();
				foreach (var t in map.listerThings.ThingsInGroup(ThingRequestGroup.Plant))
					if (cfuFruit.IsInstanceOfType(t) && cfuMyceliumOf(t) is Thing myc)
						live[myc] = live.GetValueOrDefault(myc) + 1;
				foreach (var myc in map.listerThings.ThingsOfDef(ThingDef.Named("BMT_Mycelium")))
				{
					ref int size = ref cfuActualSize(myc);
					int n = live.GetValueOrDefault(myc);
					if (size != n) { size = n; fixedCount++; }
				}
			}
			if (fixedCount > 0)
				Log.Message($"[Harmony3StrictCompat] Caveworld Flora: reset {fixedCount} fungus colony count(s) to their live mushrooms, they regrow now");
		}

		// ---- Biomes! Caverns (Caveworld Flora Unleashed): wild fungi mouseover without growth ------------------
		// FruitingBody.LabelMouseover (every wild cave fungus, Gleamcap subclass included) copies vanilla Plant's
		// getter but lost the `" (" + PercentGrowth` line, so the readout shows "Brightbells)" with no growth.
		// Re-insert it right after the label; the result goes back into the mod's own cache (cleared each TickLong).
		static void CfuGrowthInLabel(Plant __instance, ref string __result, ref string ___cachedLabelMouseover)
		{
			string label = __instance.def.LabelCap;
			if (__result == null || !__result.StartsWith(label) || __result.StartsWith(label + " (")) return;
			__result = label + " (" + "PercentGrowth".Translate((Mathf.Floor((__instance.Growth + 0.0001f) * 100f) / 100f).ToStringPercent()) + __result.Substring(label.Length);
			___cachedLabelMouseover = __result;
		}

		// ---- Hospitality: visitors in warcaskets re-geared on arrival ---------------------------------------
		// SpawnGroupUtility.GenerateNewGearFor runs PawnGenerator.RedressPawn on every visitor, which destroys all worn
		// apparel and rolls a fresh set from the pawn kind. For a warcasket kind that yields casket pieces plus whatever
		// the vanilla generator adds (free warm layer, headgear), without VFE Pirates' GeneratePawn postfix that strips
		// non-casket apparel and locks the set: Nelle arrived in a casket drawn under a vest and helmet, face on top.
		// A pawn already wearing a warcasket keeps its gear and inventory, and its casket pieces are locked again (an
		// earlier Hospitality re-gear left Nelle's pieces unlocked); everyone else is re-geared as before.
		static bool HospKeepWarcasketGear(Pawn pawn)
		{
			if (!WearsCasket(pawn)) return true;
			foreach (var a in pawn.apparel.WornApparel.Where(IsCasketPiece).ToList())
				if (!pawn.apparel.IsLocked(a)) pawn.apparel.Lock(a);
			Log.Message($"[Harmony3StrictCompat] Hospitality: {pawn.LabelShort} keeps its warcasket, skipped the arrival re-gear");
			return false;
		}

		// Hospitality ItemUtility.PocketHeadgear moves every head-covering item of an arriving guest into its inventory
		// (WearHeadgear puts it back on departure) and ignores apparel locks, so a warcasket helmet came off on arrival.
		// VFE Pirates strips all non-casket apparel from casket wearers, so skipping the whole call loses nothing.
		static bool HospKeepCasketHelmet(Pawn pawn) => !WearsCasket(pawn);

		// ---- Hospitality: Casino: visitors leave their lord duty to play slot machines ----------------------------
		// HC_SlotMachineVisitor inserts JobGiver_PlaySlotMachines at Humanlike_PostMentalState, above the lord duty
		// node, for every friendly non-player pawn; it only skips Hospitality guests and LordToil_ExitMap. So it
		// overrides any lord job: the bestower left the bestowing ceremony to gamble, guards boarding the shuttle
		// (LordToil_EnterShuttleOrLeave) were pulled off it and the shuttle left pawns behind / stayed, and leaving
		// trade caravans (LordToil_ExitMapAndEscortCarriers) ran back across the map. Only casino visitors may gamble
		// now: the incident gives them 100 silver. Anyone else (trade caravans included) carries none, and InsertCoin
		// then books a "virtual payment": silver made from nothing into the machine.
		static bool HcSlotsOnlyCasinoVisitors(Pawn pawn) =>
			pawn?.GetLord()?.LordJob?.GetType().FullName == "HospitalityCasino.LordJob_CasinoVisit";

		// ---- Hospitality: Casino: a slot machine player without a recreation need restarts its job every tick ----
		// Recreation is a colonist-only need: trade caravan pawns never have it (they played until the fix above shut
		// them out), and a casino visitor loses the one its incident adds at the next needs refresh (any hediff
		// change). The slot machine's tick action calls JoyUtility.JoyTickCheckEnd,
		// and vanilla ends the job there (InterruptForced) for a pawn without that need. The job giver hands the same
		// job out again at once (its random gate is seeded per pawn per 1024 ticks), so each such player ran a full job
		// search every tick, the giver filtering every colony building each time: 5% of the tick with 8 players among
		// 5 caravans (sampling profile 2026-11-30). The driver handles a missing need itself (it stops after 6 games,
		// and the toil ends after 1200 ticks), so for that driver and such a pawn the vanilla call is skipped: there
		// is no recreation to gain and no timetable to obey.
		static Type hcSlotDriver;
		static int hcNoNeedTicks;

		static bool HcSlotsWithoutRecreationNeed(Pawn pawn, ref bool __result)
		{
			if (pawn.needs.joy != null || pawn.jobs.curDriver?.GetType() != hcSlotDriver) return true;
			if (++hcNoNeedTicks == 2500)
				Log.Message("[Harmony3StrictCompat] Casino: slot machine players without a recreation need kept their job through 2500 ticks instead of restarting it every tick");
			__result = false;
			return false;
		}

		// ---- Ancient urban ruins: the sub-map entry giver runs its costly test before its cheap one --------------
		// JobGier_EnterSubMap (in the think tree of every non-player pawn) only ever gives a job to a pawn whose duty
		// is AssaultColony or Steal, but first asks MapPawns.PawnsInFaction(player), which on 1.7 walks every thing
		// holder on the map (AllPawnsUnspawned), plus a reach check. With 5 friendly caravans on the map that was 4%
		// of the tick for pawns that can never get the job (sampling profile 2026-11-30). Ask for the duty first.
		static bool AmSubMapDutyFirst(Pawn pawn, ref Job __result)
		{
			var duty = pawn.mindState?.duty?.def;
			if (duty == DutyDefOf.AssaultColony || duty == DutyDefOf.Steal) return true;
			__result = null;
			return false;
		}

		// ---- Hospitality: Casino: charge for table games that keep their own job driver ---------------------------
		// Casino charges only from its own drivers (poker, VFE roulette, slots): they call InsertCoin when play starts.
		// LocalTweaks gives other tables Casino's CompVendingMachine (Det's Boglegs tongo table, vanilla billiards)
		// but keeps their drivers: the tongo driver draws the tongo cards, billiards loops 600-tick shots (a per-toil
		// charge would bill every shot). So charge once per job on the first joy tick at any building that has the
		// comp, unless the driver is Casino's own. InsertCoin itself only charges pawns of another faction.
		static Type hcCompType;
		static Func<Pawn, Thing, bool> hcInsertCoin;
		static readonly Dictionary<ThingDef, bool> hcHasComp = new();
		static readonly Dictionary<int, int> hcChargedJob = new();   // pawn thingIDNumber -> job loadID

		static void HcChargeOtherTables(Pawn pawn, Building joySource)
		{
			if (joySource == null || pawn?.CurJob is not { } job) return;
			if (!hcHasComp.TryGetValue(joySource.def, out bool has))
				hcHasComp[joySource.def] = has = joySource.def.comps.Any(p => p.compClass == hcCompType);
			if (!has || pawn.jobs.curDriver?.GetType().Namespace == "HospitalityCasino") return;
			if (hcChargedJob.TryGetValue(pawn.thingIDNumber, out int charged) && charged == job.loadID) return;
			hcChargedJob[pawn.thingIDNumber] = job.loadID;
			hcInsertCoin(pawn, joySource);
		}

		// ---- Hospitality: Casino: show the pricing setting in the inspect pane ------------------------------------
		// The pricing gizmo label is the only place the setting shows. Add it under "Contains" / "Lifetime earnings",
		// with the silver InsertCoin charges per game (ceil of defaultPrice x 0 / 0.5 / 1 / 2). Payouts don't scale.
		static AccessTools.FieldRef<object, int> hcPricing;
		static MethodInfo hcItemPrice;
		static readonly string[] hcPricingKeys = { "HospitalityCasino_Free", "HospitalityCasino_Low", "HospitalityCasino_Medium", "HospitalityCasino_High" };

		static void HcPricingLine(ThingComp __instance, ref string __result)
		{
			if (string.IsNullOrEmpty(__result)) return;   // Casino shows nothing while the machine is switched off
			int pricing = hcPricing(__instance);
			if (pricing < 0 || pricing >= hcPricingKeys.Length) return;
			string line = "Pricing: " + hcPricingKeys[pricing].Translate();
			if (pricing > 0)
				line += ", " + ((float)Mathf.CeilToInt((float)hcItemPrice.Invoke(__instance, new object[] { null }))).ToStringMoney("F0") + " per game";
			__result += "\n" + line;
		}

		// ---- Dubs Apparel Tweaks + VFE Pirates: hidden apparel layers hide the warcasket ---------------------------
		// "Hide apparel" (when not drafted / indoors or not drafted) hides every worn piece on a ticked layer, and the
		// casket armor and shoulders sit on the Shell (outer) layer and the helmet on Overhead, so an undrafted wearer is
		// drawn without its casket. A warcasket is the pawn's body, not a coat: every Apparel_Warcasket piece stays drawn.
		static bool DatShowCasketPieces(Apparel apparel, ref bool __result)
		{
			if (!IsCasketPiece(apparel)) return true;
			__result = false;
			return false;
		}

		// ---- Dubs Apparel Tweaks: a pawn inside a building flips between helmet and bald ---------------------------
		// ShouldHideApparel answers "show" for any pawn that is not spawned. A pawn in a gene extractor (or any other
		// building that holds pawns) is not spawned, so DAT's indoor hat hiding switches off the moment it enters. The
		// render tree only asks again when it rebuilds (GraphicsFor fills the apparel graphics), while AdjustParms asks
		// every frame to decide whether hair shows under the hat. A tree built while the pawn walked in indoors has no
		// helmet graphic, but the per-frame answer now hides the hair under it: bald. A rebuild inside the building
		// draws the helmet. The colonist bar portrait showed either, depending on when the tree last rebuilt
		// (2026-11-27). A held pawn is now judged where it is held: SpawnedOrAnyParentSpawned, MapHeld and
		// PositionHeld in place of Spawned, Map and Position. Pawns in caravans or on the world still answer "show".
		static IEnumerable<CodeInstruction> DatHideHeldPawns(IEnumerable<CodeInstruction> instructions)
		{
			var swaps = new Dictionary<MethodInfo, MethodInfo>
			{
				[AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.Spawned))] = AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.SpawnedOrAnyParentSpawned)),
				[AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.Map))] = AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.MapHeld)),
				[AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.Position))] = AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.PositionHeld)),
			};
			int swapped = 0;
			foreach (var ins in instructions)
			{
				if (ins.operand is MethodInfo m && swaps.TryGetValue(m, out var held))
				{
					ins.operand = held;
					swapped++;
				}
				yield return ins;
			}
			if (swapped != swaps.Count)
				Log.Error($"[Harmony3StrictCompat] Dubs Apparel Tweaks ShouldHideApparel: expected {swaps.Count} Spawned/Map/Position reads, swapped {swapped}");
		}

		// ---- Dubs Apparel Tweaks: nothing hidden in vacuum -------------------------------------------------------
		// "Hide apparel when not drafted" also hides the helmet and suit of an undrafted pawn walking on an asteroid.
		// In vacuum that would harm (vanilla's 0.5 threshold) every layer is drawn, whatever the hiding mode says.
		static bool DatShowAllInVacuum(Pawn pawn, ref bool __result)
		{
			if (pawn?.MapHeld is not { } map || pawn.PositionHeld.GetVacuum(map) < VacuumUtility.MinVacuumForDamage) return true;
			__result = false;
			return false;
		}

		// The render tree only asks ShouldHideApparel when it rebuilds, and DAT rebuilds on cell changes only in its
		// "indoors or not drafted" mode, on an outdoor-temperature flip. Rebuild when a step crosses the vacuum line.
		// A pawn standing in a room that loses its air keeps the old look until it next crosses that line, drafts or
		// changes apparel: nothing here watches room vacuum over time.
		static void DatVacuumRefresh(Pawn pawn, IntVec3 nextCell, IntVec3 lastCell, bool startPath)
		{
			if (startPath || pawn.Drafted || pawn.Map is not { } map || !pawn.RaceProps.Humanlike
				|| !nextCell.InBounds(map) || !lastCell.InBounds(map)) return;
			if (lastCell.GetVacuum(map) >= VacuumUtility.MinVacuumForDamage == nextCell.GetVacuum(map) >= VacuumUtility.MinVacuumForDamage) return;
			pawn.apparel?.Notify_ApparelChanged();
			PortraitsCache.SetDirty(pawn);
		}

		// ---- VEF shield field on apparel: bubble drawn where a held wearer last stood -----------------------------
		// CompShieldField.Draw puts the bubble at the wearer's TrueCenter, which reads Position. A wearer inside a gene
		// extractor is not spawned and keeps the Position of the cell it entered from (the interaction spot). Zoomed
		// out, the game draws pawns from the cached atlas, and that path calls DrawEquipmentAndApparelExtras, so the
		// extractor's occupant drew a full archoplate bubble (VRE Archon, radius 2) beside the machine; zoomed in, the
		// render tree path draws no worn extras and it disappeared (2026-11-27). Vanilla's shield belt only shows on a
		// spawned wearer (CompShield.ShouldDisplay); the field now does the same. Shield fields on buildings are unchanged.
		static bool ShieldFieldSkipUnspawned(ThingComp __instance) => __instance.parent is not Apparel { Wearer: { Spawned: false } };

		// ---- Vanilla: render tree keeps the draw requests it built while the pawn was not spawned -------------------
		// PawnRenderTree.ParallelPreDraw rebuilds its draw request list only when PawnDrawParms.ShouldRecache sees a
		// change (facing, posture, flags, bed, carried thing, ...) or a node asks for it. PawnRenderNodeWorker_Carried
		// also needs pawn.Spawned, and its PostDraw is what draws worn extras (VEF shield bubbles) and carried things on
		// the zoomed-in path. Spawned is not one of the compared parms: a list rebuilt while the pawn sat in the gene
		// extractor (the extraction hediff dirties its graphics) had no carried node, and after the pawn stepped out with
		// the same parms the archoplate bubble stayed missing until drafting forced a rebuild (2026-11-27). The reverse
		// case left the node in the list of a pawn that just entered a building. Ask for a rebuild whenever a pawn
		// spawns or despawns; it costs one request-list rebuild on the next drawn frame.
		static void RenderRecacheOnSpawnChange(Pawn __instance)
		{
			if (__instance.Drawer.renderer?.renderTree?.rootNode is { } root) root.requestRecache = true;
		}

		// ---- Childhood Backstories + Altered Carbon 2: gestated sleeves get a childhood backstory at 13 --------------
		// ZCB's postfix on LifeStageWorker_HumanlikeAdult.Notify_LifeStageStarted swaps a colony/tribe child backstory
		// for one of its own, adds its skill gains, forced traits and passions. A sleeve gestator ages its pawn from
		// 0 (AdjustAge), so every gestated sleeve crosses 13 inside the vat. Its records are all 0, and 0/0 is NaN,
		// which passes ZCB's "at least 10% of the time as prisoner" ratio test: both empty sleeves came out as
		// "juvenile delinquent" with +2 Melee/Social/Artistic (2026-11-25). A body without a mind has no childhood:
		// skip ZCB for a pawn inside a sleeve gestator or registered as an empty sleeve.
		static Func<Pawn, bool> acEmptySleeve;

		static bool ZcbSkipSleeves(Pawn pawn) =>
			pawn?.ParentHolder?.GetType().Name != "Building_SleeveGestator" && !acEmptySleeve(pawn);

		// ---- VPE: "Locked: Requires a Royal Title" on the Dignified focus of a titled pawn -----------------------------
		// MeditationUtilities.CanUnlock (may the Dignified focus be bought with a psycast point) refuses with
		// "VPE.LockedTitle" when the pawn has no royalty, no title, or !CanUpdateTitleOfAnyFaction, which means "has not
		// got the honor for its next title". The focus tab appends that reason to every focus tooltip, usable or not, so
		// Knights with 0 and 4 honor showed a white (usable) Dignified icon saying it needs a royal title (2026-11-27).
		// The title is what the message names: the honor clause is dropped, so any title passes.
		static IEnumerable<CodeInstruction> VpeDignifiedNeedsAnyTitle(IEnumerable<CodeInstruction> instructions)
		{
			var canUpdate = AccessTools.Method(typeof(Pawn_RoyaltyTracker), nameof(Pawn_RoyaltyTracker.CanUpdateTitleOfAnyFaction));
			int swapped = 0;
			foreach (var ins in instructions)
			{
				if (ins.Calls(canUpdate))
				{
					ins.opcode = OpCodes.Call;
					ins.operand = AccessTools.Method(typeof(Harmony3StrictCompatMod), nameof(AnyTitleIsEnough));
					swapped++;
				}
				yield return ins;
			}
			if (swapped != 1)
				Log.Error($"[Harmony3StrictCompat] VPE MeditationUtilities.CanUnlock: expected one CanUpdateTitleOfAnyFaction call, replaced {swapped}");
		}

		// The focus tab (its only caller) appends CanUnlock's reason to the tooltip of every focus, including ones the
		// pawn can already use: Anteater's Natural focus (from his own natural meditation, psylink from the anima tree)
		// said "Locked: Cannot be unlocked with points" under a white icon. A focus the pawn can use needs no unlock, so
		// it reports no reason; the buy button only shows for foci the pawn cannot use, so it is unaffected.
		static void VpeUsableFocusNoLockLine(MeditationFocusDef focus, Pawn pawn, ref bool __result, ref string reason)
		{
			if (__result || focus == null || pawn == null || !focus.CanPawnUse(pawn)) return;
			__result = true;
			reason = null;
		}

		// Same stack shape as Pawn_RoyaltyTracker.CanUpdateTitleOfAnyFaction(out Faction): the caller already checked
		// that the pawn has a title.
		static bool AnyTitleIsEnough(Pawn_RoyaltyTracker royalty, out Faction faction)
		{
			faction = null;
			return true;
		}

		// ---- Better Workbench Management + Nice Bill Tab: bills past the 15th are not pasted -------------------------
		// BWM's bill copy/paste (BillCopyPaste.CanWorkTableDoRecipeNow, the only caller of Main.GetMaxBills) only pastes
		// into a bench with fewer bills than GetMaxBills: vanilla's BillStack.MaxCount of 15, or 125 when the No Max
		// Bills mod is loaded. Nice Bill Tab adds bills with no limit, so the fabrication benches here carry 24-35
		// bills. Pasting "copy all" stopped at the 15th bill (the bionics further down the list were left out), and on
		// a bench that already had 15 CanPasteInto was false, so Nice Bill Tab hid the paste button as if the clipboard
		// were empty (2026-11-27). With Nice Bill Tab loaded, BWM gets the same 125 it uses for No Max Bills.
		static void BwmPasteLimitForNiceBillTab(ref int __result)
		{
			if (__result < 125) __result = 125;
		}

		// Nice Bill Tab animates the bill being worked only when a free colonist's job has it
		// (IsAnyColonistWorkingOnBill reads mapPawns.FreeColonists of the current map), so a bill run by a mech (a
		// fabricor at an electric arc furnace, 2026-12-10) or a slave never shows as active. Same check over every
		// spawned player pawn on the bench's own map.
		static bool NbtActiveBillAnyPlayerPawn(Bill bill, ref bool __result)
		{
			__result = false;
			if (bill?.billStack?.billGiver is not Thing bench || bench.MapHeld is not { } map) return false;
			foreach (var pawn in map.mapPawns.SpawnedPawnsInFaction(Faction.OfPlayer))
				if (!pawn.Downed && pawn.CurJob?.bill == bill) { __result = true; break; }
			return false;
		}

		// ---- Nice Bill Tab: Bills tab dead after a save + load when a bill's one allowed ingredient is not a stuff ----
		// GetMaterialFromBill hands the bill icon a tint material: the only def the bill's ingredient filter allows.
		// Its guard against single-ingredient recipes reads ThingFilter.thingDefs, which a new bill copies from the
		// recipe but vanilla never saves, so the guard only holds until the first load. After it, "Salvage laser
		// weapon" (Laser Weapons; only advanced components allowed, product made from stuff through UnfinishedBase)
		// passed the component to BuildableDef.GetColorForStuff, which reads stuff.stuffProps: NullReferenceException
		// in the middle of the tab on every frame, the bench's bills unreachable and a scroll view left open
		// (2026-12-09). A material that is not a stuff is dropped; the icon then gets the product's default stuff,
		// as it does for a new bill.
		static void NbtIconTintFromStuffOnly(ref ThingDef material)
		{
			if (material is { IsStuff: false }) material = null;
		}

		// ---- Childhood Backstories: "surgery victim" body purists in a transhumanist colony --------------------------
		// ZCB_SurgeryVictim ("distrusts doctors, as every hospital visit seems to result in a new artificial part") is
		// picked for any child with 2+ added or implanted parts and forces Body Purist. Its only guard is the
		// Transhumanist trait. In a transhumanist colony the child's own ideoligion says "Body modification: Approved"
		// and gives it "No artificial enhancement" (-3) until it gets a bionic, so a child raised by fully bionic
		// parents does not grow up resenting implants (personal tweak, 2026-11-27): a backstory that forces Body Purist
		// is not acceptable for a pawn whose ideoligion has the BodyMod_Approved precept. Applies to any ZCB backstory
		// that forces the trait, so a later one is covered too.
		static PreceptDef bodyModApproved;
		static void ZcbNoPuristInTranshumanists(BackstoryDef __instance, Pawn pawn, ref bool __result)
		{
			bodyModApproved ??= DefDatabase<PreceptDef>.GetNamedSilentFail("BodyMod_Approved");
			if (!__result || bodyModApproved == null || __instance.forcedTraits == null || pawn?.Ideo?.HasPrecept(bodyModApproved) != true) return;
			foreach (var trait in __instance.forcedTraits)
				if (trait.def == TraitDefOf.BodyPurist)
				{
					__result = false;
					return;
				}
		}

		// ---- VEF shield bubble: "no ranged attacks" also stops beating out fire --------------------------------------
		// CompShieldBubble.CompAllowVerbCast with dontAllowRangedAttack refuses every verb whose IsMeleeAttack is false,
		// i.e. anything not derived from Verb_MeleeAttack. The native Verb_BeatFire derives from Verb, so a VFE Pirates
		// Brute warcasket wearer (the only def with that flag) takes firefighting jobs and stands next to the fire forever:
		// Tormin, 2026-11-25, 4,800 ticks in the beat toil, verb never fired. Beating fire is not an attack: allow it.
		static bool BubbleAllowsBeatFire(Verb verb, ref bool __result)
		{
			if (verb is not Verb_BeatFire) return true;
			__result = true;
			return false;
		}

		static bool IsCasketPiece(Apparel a) => a?.GetType().Name == "Apparel_Warcasket";
		internal static bool WearsCasket(Pawn p) => p?.apparel?.WornApparel.Any(IsCasketPiece) == true;

		// ---- VFE Pirates: gene graphics stick out of a warcasket ---------------------------------------------------
		// A warcasket is the wearer's whole body, but VFE Pirates hides nothing of the pawn: its pieces have no render
		// skip flags, and the only render patch keeps the casket helmet visible. Gene attachments still draw. Ears
		// mostly vanished under the big helmet sprite, but a tail stuck out past the casket (Tormin, 2026-11-27).
		// While a warcasket is worn, every gene render node (and so its children) is left out of the draw request
		// list. PawnRenderNode.AppendRequests only runs when the tree rebuilds that list, and putting on or taking off
		// apparel dirties the tree, so this costs nothing per frame. Covers casket mods built on VFE Pirates' bases
		// (Overlord Warcasket).
		static bool WarcasketHidesGeneNodes(PawnRenderNode __instance, PawnDrawParms parms) =>
			__instance.gene == null || !WearsCasket(parms.pawn);

		// ---- Giddy-Up 2: caravan mounts forget the caravan's destination ------------------------------------
		// MountUtility.Dismount sets a non-player animal's duty focus to the cell it stands on. For a trade caravan
		// still in LordToil_Travel that duty is TravelOrLeave to the chill spot, so the animal parks where its rider
		// stepped off (seen 2026-11-01: two Patreons muffalos at a wall 55 cells short). Vanilla only advances the
		// caravan once every member is near the chill spot, so it never arrives, never trades, never leaves.
		// The same overwrite turns a caravan animal's Follow/Escort-the-trader duty into "follow a cell".
		// Keep the focus across Dismount for lord animals when it is a TravelOrLeave destination or a pawn/thing to
		// follow; other cell foci (visitors' Defend spot etc.) still get Giddy-Up's parking behaviour.
		static void GuKeepTravelFocus(Pawn __1, out LocalTargetInfo __state)
		{
			var duty = __1?.mindState?.duty;
			__state = duty != null && __1.GetLord() != null && (duty.def == DutyDefOf.TravelOrLeave || duty.focus.HasThing)
				? duty.focus : LocalTargetInfo.Invalid;
		}

		// Dismount only rewrites the focus of the duty object already there, so putting the old focus back is exact.
		static void GuRestoreTravelFocus(Pawn __1, LocalTargetInfo __state)
		{
			var duty = __1?.mindState?.duty;
			if (__state.IsValid && duty != null)
				duty.focus = __state;
		}

		// ---- RimWorld: Waves: spent swimmer is "anesthetized" --------------------------------------------------
		// Swimming.Limits knocks out a pawn whose rest ran out in deep water with HealthUtility.TryAnesthetize, so the
		// log and health tab say "anesthetic" (dead crows on the sea, 2026-12-11). Same knock-out, own hediff
		// (H3SC_WavesDrowning, a copy of Anesthetic with another label). Waves never reads the hediff back.
		static IEnumerable<CodeInstruction> WavesDrownHediffTranspiler(IEnumerable<CodeInstruction> instructions) =>
			Transpilers.MethodReplacer(instructions,
				AccessTools.Method(typeof(HealthUtility), nameof(HealthUtility.TryAnesthetize)),
				AccessTools.Method(typeof(Harmony3StrictCompatMod), nameof(WavesDrownHediff)));

		static bool WavesDrownHediff(Pawn pawn)
		{
			var def = DefDatabase<HediffDef>.GetNamedSilentFail("H3SC_WavesDrowning");
			if (def == null) return HealthUtility.TryAnesthetize(pawn);
			if (!pawn.RaceProps.IsFlesh) return false;
			pawn.health.forceDowned = true;
			pawn.health.AddHediff(def);
			pawn.health.forceDowned = false;
			return true;
		}

		// ---- Giddy-Up 2: rider sent into a shuttle gives up after parking the mount ------------------------------
		// JobDriver_Mounted.RiderShouldDismount parks the mount once the rider's destination is under 25 cells away.
		// It saves that destination as a bare cell (pather.Destination.Cell) and later restarts the rider's path with
		// StartPath(cell, Touch). The rider was walking to a Thing; as a cell that is the building's centre, and for a
		// quest shuttle every cell touching the centre is shuttle too, so the path fails, the job ends ErroredPather,
		// the rider stands for the vanilla wait and then wanders off (reproduced 2026-11-25: Anteater on Radyak 2,
		// "Get in shuttle" from 30 cells). Both StartPath calls in that method go through GuStartPathOnThing: when the
		// target cell is not walkable and a spawned Thing in the rider's current job covers it, the path goes to that
		// Thing. The parking spot itself is always walkable, so that call is unchanged.
		static readonly AccessTools.FieldRef<Pawn_PathFollower, Pawn> guPatherPawn = AccessTools.FieldRefAccess<Pawn_PathFollower, Pawn>("pawn");

		static IEnumerable<CodeInstruction> GuRepathToThingTranspiler(IEnumerable<CodeInstruction> instructions) =>
			Transpilers.MethodReplacer(instructions,
				AccessTools.Method(typeof(Pawn_PathFollower), nameof(Pawn_PathFollower.StartPath)),
				AccessTools.Method(typeof(Harmony3StrictCompatMod), nameof(GuStartPathOnThing)));

		static void GuStartPathOnThing(Pawn_PathFollower pather, LocalTargetInfo dest, PathEndMode peMode)
		{
			if (!dest.HasThing && dest.Cell.IsValid && guPatherPawn(pather) is { Map: { } map, CurJob: { } job } && !dest.Cell.Walkable(map))
				dest = GuCovering(job.targetA, dest.Cell, map) ?? GuCovering(job.targetB, dest.Cell, map) ?? GuCovering(job.targetC, dest.Cell, map) ?? dest;
			pather.StartPath(dest, peMode);
		}

		static LocalTargetInfo? GuCovering(LocalTargetInfo target, IntVec3 cell, Map map) =>
			target.Thing is { Spawned: true } thing && thing.Map == map && thing.OccupiedRect().Contains(cell) ? thing : null;

		// ---- Positive Connections: Den room role null-refs on a one-sided region link ----------------------------
		// RoomRoleWorker_Den.CountDoors walks region links without the null checks vanilla uses: a link with only one
		// region registered gives GetOtherRegion / RegionA / RegionB == null. The exception leaves Room.role null
		// (UpdateRoomStatsAndRole clears its dirty flag first), and null passes Gizmo_RoomStats' "Role != None" test,
		// so the room stats gizmo then throws for every building in that room and the whole gizmo grid stops drawing
		// (VVE garage, 2026-11-15). Same count, null regions skipped.
		static bool DenCountDoorsNullSafe(Room room, ref int __result)
		{
			var seen = new HashSet<Region>();
			var doors = new HashSet<Building_Door>();
			foreach (var region in room.Regions)
				foreach (var link in region.links)
				{
					var other = link.GetOtherRegion(region);
					if (other == null || other.type != RegionType.Portal || !seen.Add(other)) continue;
					var door = other.door;
					foreach (var l in other.links)
						if (LeadsOut(l.RegionA) || LeadsOut(l.RegionB)) { doors.Add(door); break; }
					bool LeadsOut(Region r) => r != null && r.Room != room && r != other && r.door != door;
				}
			__result = doors.Count;
			return false;
		}

		// ---- Goji's Misc Genes: Parroting null-refs on an unspawned recipient -----------------------------------
		// Its InteractionWorker.Interacted postfix makes a recipient with the Parroting gene answer with the same
		// interaction: recipient.interactions.TryInteractWith(...). A despawned pawn has no interactions tracker
		// (PawnComponentsUtility.RemoveComponentsOnDespawned nulls it), and Living Bonds' BabyBabbleName interacts with
		// a baby while it is carried: NullReferenceException every ~40 s from LivingBonds_Manager.GameComponentTick
		// (2026-11-15). No tracker, no parroting; the original interaction is already done at this point.
		static bool GojiParrotNeedsTracker(Pawn recipient) => recipient?.interactions != null;

		// ---- Vanilla Social Interactions Expanded: teaching without a stored topic throws ------------------------
		// VSIE stores a teacher's topic (pupil + skill) in RandomSelectionWeight and InteractionWorker_Teaching.Interacted
		// reads it with teachersWithPupils[initiator]: KeyNotFoundException when the interaction was started any other
		// way. Goji's Misc Genes' Parroting gene does that: the pupil answers with the same interaction, so the pupil
		// "teaches" back with no topic and the exception aborts the first teacher's tick ("Exception ticking Gao ...
		// The given key 'Sarmiento' was not present in the dictionary", 2026-11-15; logged once per pawn, then silent).
		// Without a topic, pick one the way VSIE does; if the initiator has nothing to teach, end quietly.
		static MethodInfo vsieSkillToTeach, vsieManager;
		static FieldInfo vsiePupils;
		static ConstructorInfo vsieTopic;

		static bool VsieTeachNeedsTopic(object __instance, Pawn initiator, Pawn recipient, ref string letterText, ref string letterLabel,
			ref LetterDef letterDef, ref LookTargets lookTargets)
		{
			if (vsiePupils.GetValue(vsieManager.Invoke(null, null)) is not IDictionary topics || topics.Contains(initiator)) return true;
			if (initiator.skills != null && recipient?.skills != null && vsieSkillToTeach.Invoke(__instance, [initiator, recipient]) is SkillDef skill)
			{
				topics[initiator] = vsieTopic.Invoke([recipient, skill]);
				return true;
			}
			letterText = null;
			letterLabel = null;
			letterDef = null;
			lookTargets = null;
			return false;
		}

		// ---- Trade caravan led by a non-trader pawn kind --------------------------------------------------
		// GetTraderCaravanRole calls a pawn the Trader only when kindDef.trader is set. Some caravans carry their
		// trader role (Pawn_TraderTracker.traderKind) on a pawn whose kind is not a trader kind (a Patreons
		// Mercenary_Gunner, 2026-11-01; origin unknown). That pawn then counts as a Guard: FindTrader returns null,
		// so LordJob_TradeWithColony never sees mindState.traderDismissed, and once leaving,
		// LordToil_ExitMapAndEscortCarriers gives the trader an Escort duty on itself, so the caravan never exits.
		// A guard that actually holds a trader kind is the trader.
		static void TraderRoleByTraderKind(Pawn p, ref TraderCaravanRole __result)
		{
			if (__result == TraderCaravanRole.Guard && p?.TraderKind != null)
				__result = TraderCaravanRole.Trader;
		}

		// ---- Patched-mod change detection ---------------------------------------------------------------
		// Every foreign method this mod touches is fingerprinted (FNV-1a 64 of its IL bytes; Tools/ilhash.py
		// prints the same number). A changed or vanished method means that mod updated, so the fix it covers
		// must be re-checked: red error in the log, but the fix still applies until someone removes it.
		static readonly Dictionary<string, ulong> Fingerprints = new()
		{
			["SensibleBedOwnership.Patch_ReservationManager:Prefix"] = 0xC02F4F892C656903,                       // 2026-10-28
			["LevelUp.Patcher:DirtyAptitudesPostfix"] = 0xE6A4CB86C9A72804,                                   // Level Up! 1.6 DLL, 2026-11-17 (no announcements for unspawned pawns)
			["LevelUp.Patcher:LearnPostfix"] = 0x425B4856BEAB93EA,
			["Verse.HediffComp_MessageBase:Message"] = 0x8B4CA945140D8D26,                                     // game 1.7.5011, 2026-11-18 (no post without message text)
			["StylishDialogs.CollageLayout:Decoration"] = 0x7438EC06C7138239,                              // Stylish Dialogs 1.7, DLL of 2026-12-06 21:03 (centre the panel)
			["StylishDialogs.DialogCollagePatch:Get"] = 0xFCCFA9377143C1D8,
			["StylishDialogs.DialogCollagePatch:Place"] = 0x79D5DA341847107C,
			["VFEPirates.JobDriver_DoWelding:CollectIngredientsToils"] = 0x98754CD024471CA6,               // VFE Pirates 1.7 + Shelf Stack Logistics, 2026-11-21 (welding uses the pickup point)
			["VFEPirates.JobDriver_DoWelding:CollectIngredientsToils/MoveNext"] = 0x8E5A0D6D7B3FDABF,
			["Shelf.HarmonyPatches:JumpIfTargetInisdeBillGiver"] = 0x91BAAC88B99DC4C8,                             // Shelf Stack Logistics Reworked DLL of 2026-12-09 (same 5 parameters, __instance still unread)
			["RimWorld.PlaceWorker_MonumentMarker:AllowsPlacing"] = 0x4FFA9591961ADF55,                        // game 1.7.5011, 2026-11-18 (VE pipes count as conduits)
			["RimWorld.MonumentMarker:get_FirstDisallowedBuilding"] = 0x1C094DA0682CB079,
			["Rachek128.RitualAttenuation.RitualExtendedDataRef:get_Comp"] = 0x357FBBDFAE580E43,               // Ritual Size Attenuation 1.6 DLL, 2026-11-16
			["RimPacts.WorldComponent_RimPacts:TryRevertConquered"] = 0x20D53DF606F689C2,                  // RimPacts 1.7, 2026-11-17 16:55 (no revolt to an absorbed faction)
			["RimPacts.WorldComponent_RimPacts:OriginalOwnerOf"] = 0x7A2ADEAC3FD7BA63,
			["RimPacts.WorldComponent_RimPacts:WorldComponentTick"] = 0xF6CF51711840F579,                  // RimPacts 1.7, 2026-11-17 (auto-defense wounds)
			["RimPacts.WorldComponent_RimPacts:DefAutoTick"] = 0xE551C9A77C4672D8,
			["RimPacts.WorldComponent_RimPacts:DefAutoOne"] = 0xC4DB7EBE746E875E,
			["RimPacts.WorldComponent_RimPacts:WardLordPawns"] = 0x7724DA3409C9A731,                    // RimPacts 1.7, DLL of 2026-11-17 16:55
			["RimPacts.HediffComp_RptDropOnPlayerOwned:CompPostTick"] = 0x15979899F58581E4,
			["RimPacts.WorldComponent_RimPacts:CaravanGuardStep"] = 0x9AF75C085C4C990A,
			["RimWorldWaylith.Imgui.ImGuiHost+Activation:.ctor"] = 0x2D5EA0CDB659849D,                   // game 1.7.5026 RimWorld.dll
			["Verse.PawnRenderNode:AppendRequests"] = 0xB6FD4E7A912F7859,                                    // game 1.7.5021 (warcasket hides gene nodes)
			["RimWorld.WorkGiver_CookFillHopper:HopperFillFoodJob"] = 0xB17AA92DA35B8CFB,                    // game 1.7.5021 (fill-hopper job needs a good store cell)
			["RimWorld.TaleRecorder:RecordTale"] = 0xAB43946278FA17A0,                                       // game 1.7.5021 (Wounded tale keeps the room's last stats)
			["RimWorld.TaleData_Surroundings:GenerateFrom"] = 0xCE3ED3BEDE63A794,
			["QualityBuilder._WorkGiver_ConstructFinishFrames:kickUnqualifiedBuilders"] = 0x75F01218DAC0B98D, // QualityBuilder Unofficial 1.7, DLL of 2026-11-05 (kick scan reads spawned pawns)
			["DressForTheWeather.PawnsArriveUtilities:DressPawnAppropriately"] = 0xF6A3084C72CDCFB6,   // Dress for the Weather 1.7, DLL of 2026-10-27
			["DressForTheWeather.PawnsArriveUtilities:InitializeApparelPairs"] = 0x642A784DF0292B51,
			["DressForTheWeather.IncidentWorker_NeutralGroup_SpawnPawns:Postfix"] = 0xB1048B0DC4E3B6FC,
			["Impact.ArmorDeflection:Prefix"] = 0x31A4B4B031D77B6E,                                         // IMPACT - Combat Overhaul 1.7, DLL of 2026-10-29
			["RimWorld.IncidentWorker_Raid:TryGenerateRaidInfo"] = 0xB6482A87A90DA315,                          // game 1.7.5013, 2026-11-18 (pawns are spawned by the time it returns)
			["EventImagePopup.Patch_WindowStackAdd:Prefix"] = 0x00132F0F81DC7AF4,                              // Event Image Popup, DLL of 2026-12-19 (only Dialog_NodeTree inside a letter or incident scope)
			["EventImagePopup.ImageResolver:ResolveForIncident"] = 0x1711E1938DBBA604,
			["RimWorld.CompShuttle:CompTick"] = 0xD2077644A5130B15,
			["RimWorld.CompRechargeable:CompTick"] = 0xEC6B05C5CFC241B6,                                     // game 1.7.5014, 2026-11-24 (recharge bar inside a one-tile-tall machine)
			["Verse.SubEffecter_ProgressBar:SubEffectTick"] = 0x5876435E247BE0A4,                            // game 1.7.5028, 2026-12-03 (new mote when the old one expired)
			["RimWorld.Building_GeneExtractor:CanAcceptPawn"] = 0xE1C48CA450FA01FE,                         // game 1.7.5028, 2026-12-04 (no deathresting pawn in the extractor)
			["AutoExtractGenes.AutoExtractGenesAssignerComp:checkForInsertions"] = 0x6CE6C7A1EF70BC3B,   // AutoExtractGenes 1.7, DLL of 2026-11-08 (drop a pick that started deathrest)
			["RimWorld.RestUtility:FindBedFor"] = 0xCE4EEDB9D9589F1C,                                     // game 1.7.5014, 2026-11-25 (medical bed search for a carried baby)
			["RimWorld.RaidStrategyWorker:CanUseWith"] = 0xE5B65CD0BED9FC9B,                              // game 1.7.5014, 2026-11-25 (VRE Archon raid strategy for Archons only)
			["RimWorld.RestUtility+<>c__DisplayClass14_1:<FindBedFor>b__0"] = 0xF420D74CA12B3713,
			["RimWorld.QuestGen.QuestNode_Root_Mission_AncientComplex:TryGetRequiredColonistCount"] = 0xF1A18F71C1B268D3,  // game 1.7.5014, 2026-11-29 (ancient complex mission asks for at most half the fighters)
			["RimWorld.GravshipUtility:PreLaunchConfirmation"] = 0x238E727F755291FA,                          // game 1.7.5014, 2026-11-24 (launch warning when VGE keeps the map)
			["RimWorld.RitualOutcomeEffectWorker_GravshipLaunch:Apply"] = 0xAB68EB35B0C5C20C,
			["VanillaGravshipExpanded.WorldComponent_GravshipController_TakeoffEnded_Patch:Prefix"] = 0xAD4B699E06C29F70,              // VGE 1.7, DLL of 2026-12-04 (keeps the map when a colonist stays)
			["VanillaGravshipExpanded.WorldComponent_GravshipController_TakeoffEnded_Patch:CanEverKeepThisMap"] = 0x39CC9942684F2E49,
			["VanillaGravshipExpanded.WorldComponent_GravshipController_TakeoffEnded_Patch:ShouldAlwaysKeepThisMap"] = 0xEA75BDCC26C6EAFF,
			["GravshipFleet.FleetLaunchHold:Hold"] = 0x69077941E15698DD,                                     // Gravship Fleet 1.7, DLL of 2026-12-15 (lets LeaveShip visitors walk off)
			["RimWorld.RitualBehaviorWorker_GravshipLaunch:TryExecuteOn"] = 0xA594A3BDC115CEC3,                // game 1.7.5021 (non-crew pawns leave the ship at launch)
			["RimWorld.StageEndTrigger_RoleArrivedAndSpectatorsOnSubstructure:ArrivedCheck"] = 0x2C2EE474640B152B,
			["BetterGravshipLaunch.LeaveShip:SendOff"] = 0x616F2E879F55FDAB,                                // Better Gravship Launch 2026-12-10 (non-crew send-off stands down)
			["VanillaGravshipExpanded.WorldComponent_GravshipController_TakeoffEnded_Patch+<>c__DisplayClass0_0:<Prefix>g__AbandonTile|1"] = 0x3FABB39FA9536AE4, // VGE 1.7, DLL of 2026-12-04 (BAS gravship flag)
			["BetterAbandonedSettlements.Patches:AbandonMapPrefix"] = 0xE694E2BEC4B5959B,                   // BAS 1.1.1, DLL of 2026-10-31 12:43
			["BetterAbandonedSettlements.Patches:AbandonMapFinalizer"] = 0x80BD445544A465A2,
			["VanillaQuestsExpandedTheGenerator.CompAbilityCraftAnARCComponent:Apply"] = 0xA99D1505A77AE8CC, // VQE The Generator 1.6 DLL of 2026-07-08 (finds the component in the cell)
			["VanillaQuestsExpandedTheGenerator.Building_GenetronWithCalibration:Tick"] = 0xC593D0DEFD1BAE0D,  // same DLL (calibration timer never reset)
			["VanillaQuestsExpandedTheGenerator.Building_GenetronWithCalibration:Signal_CalibrationStarted"] = 0xE048083040DDCFA9,
			["VanillaQuestsExpandedTheGenerator.Building_GenetronWithFuelRodCalibration:Tick"] = 0xBBE5A78F0E593CC7,
			["VanillaQuestsExpandedTheGenerator.Building_GenetronWithFuelRodCalibration:Signal_FuelRodCalibrationStarted"] = 0x226F3DB2D29984C3,
			["VanillaQuestsExpandedTheGenerator.Building_GenetronOverdrive:ExposeData"] = 0x847A9B0CA89A1B26,         // same DLL (overdrive cooldown flag never saved)
			["VanillaQuestsExpandedTheGenerator.Building_Genetron:StoreGraphics"] = 0x6D648A86F697A7C5,           // same DLL (overlay list refilled on a second spawn)
			["VanillaGravshipExpanded.CompResourceTrader_AstrofuelSynthesizer:Notify_LinkRemoved"] = 0x851CBD985DF79C9A, // VGE 1.7 DLL of 2026-12-04 (unlink without a pipe net breaks the launch)
			["RimWorld.Planet.Gravship:CopyAreas"] = 0x3CCB179BE1D48D26,                                     // game 1.7.5028, 2026-12-07 (ship's cells leave the old map's areas)
			["RimWorld.Dialog_BeginLordJob:DrawQualityDescription"] = 0x9E4864CA4818314F,                    // game 1.7.5028, 2026-12-10 (launch dialog grows to fit its outcome text)
			["Verse.VacuumUtility:IsRoomAirtight"] = 0x25FCF8380B06E96E,                                     // game 1.7.5028, 2026-12-07 (airtight launch warning reads cardinal border cells)
			["VanillaGravshipExpanded.Building_VacBarrier_Recolorable:GetGizmos"] = 0x61BE3B0B0A17CA00,      // VGE 1.7 DLL of 2026-12-04 (color buttons once per frame)
			["VanillaGravshipExpanded.Building_VacBarrier_Recolorable+<GetGizmos>d__18:MoveNext"] = 0xC97905AEE74CB979,
			["RimWorld.Building_GravEngine:UpdateSubstructureIfNeeded"] = 0xA1D5B1C13E054020,               // 1.7.5028 (nested flood fill with two engines on a map)
			["VFEMedieval.RecipePatches:ContractedRecipe"] = 0x136DBCCAEF38BCED,                               // VFE Medieval 2 1.6 DLL, 2026-12-05 (new clone per call)
			["ImprovedWorkbenches.BillCopyPaste:DoPasteInto"] = 0x53836C026B542BFA,                            // BWM 1.7 Waylith, 2026-12-05 (workbench overload)
			["RimWorld.PlaceWorker_PreventInteractionSpotOverlap:AllowsPlacing"] = 0xC90FDBFB9EAA2B86,          // game 1.7, 2026-12-05 (Replace Stuff same-def swap)
			["RimWorld.Selector:SelectUnderMouse"] = 0x68299998A221A232,                                    // game 1.7.5013, 2026-11-18
			["RimWorld.Selector+<>c:<SelectUnderMouse>b__45_0"] = 0x1EF550DF9A8BDED4,
			["Verse.GizmoGridDrawer:DrawGizmoGrid"] = 0x465B0655C9E031CB,
			["RimWorld.PawnRelationWorker_Sibling:CreateRelation"] = 0xBC8315FD823A2BE7,                                              // game 1.7.5011, 2026-11-16
			// VEF 1.7 MVCF.dll, 2026-10-31
			["MVCF.Utilities.VerbStatsUtility:GetStatValue"] = 0xD8D6231F3636EDA6,
			["MVCF.Utilities.VerbStatsUtility:CreateAverageStat"] = 0x84176811F378C4DC,                           // StatDef overload
			["MVCF.Utilities.VerbStatsUtility:DisplayStatsForVerbs"] = 0xEBB2B7BE6E76805E,
			["MVCF.Utilities.VerbStatsUtility:DisplayStatsForVerbs/MoveNext"] = 0xA4DD7A2F7F4A707B,
			["VEF.Weapons.VerbUtility+VerbProperties_AdjustedRange_Patch:Prefix"] = 0xF016C9608CB03F43,       // VEF 1.7, 2026-12-12 (NaN __state sentinel; still mutates shared range)
			["VEF.Weapons.VerbUtility+VerbProperties_AdjustedRange_Patch:Finalizer"] = 0x3E2CE933C3DFA2A5,
			["TriumphantResearch.Window_ResearchComplete:.ctor"] = 0xC0C2E8626AE0A3CB,                            // Triumphant Research, DLL of 2026-12-06 03:58 (Debug build)
			["GiddyUp.IsMountableUtility:IsMountable"] = 0xB1310B3C05E94160,                                   // Giddy-Up 2 Continued 1.7, DLL of 2026-12-20 (no forbidden / allowed-area test on the animal)
			["GiddyUp.MountUtility:Dismount"] = 0x1C495C1660E78AF9,                                                // Giddy-Up 2 Continued 1.7, DLL of 2026-12-20 (Dismount still parks lord animals)
			["GiddyUp.Jobs.JobDriver_Mounted:RiderShouldDismount"] = 0x0B5C8A2E59A39C02,                          // Giddy-Up 2 Continued 2.2.5, DLL of 2026-12-20 (parking re-path to a building's centre cell)
			["RimWorldWaves.Swimming:Limits"] = 0x54BD8D57414EBBB4,                                            // RimWorld: Waves 1.5.2, 2026-12-10 (drowning hediff instead of Anesthetic)
			["PositiveConnectionsNmSpc.RoomRoleWorker_Den:CountDoors"] = 0x3CD5612235092B15,                                    // Positive Connections 1.7, 2026-11-15
			["GojisMiscGenes.InteractionWorker_Interacted_Patch:Postfix"] = 0x0DC1938A4ABAED83,                       // Goji's Misc Genes 1.7, 2026-11-15
			["Hospitality.Utilities.SpawnGroupUtility:GenerateNewGearFor"] = 0xC7A47125AA159971,                  // Hospitality 1.7, DLL of 2026-11-20 21:09 (rebuild, body unchanged)
			["Hospitality.Utilities.ItemUtility:PocketHeadgear"] = 0xEC7B03B8570A7845,                       // Hospitality 1.7, DLL of 2026-11-20 21:09 (rebuild, body unchanged)
			["QuickFast.Source.H_ApparelPatches:ShouldHideApparel"] = 0x1CBEA167E2B1AAE0,               // Dubs Apparel Tweaks 1.7, DLL of 2026-10-14 11:20
			["QuickFast.Source.H_ApparelPatches:PatherCheck"] = 0xA11BAE4D3E37B457,                     // Dubs Apparel Tweaks 1.7, DLL of 2026-10-14 11:20
			["VEF.Apparels.CompShieldField:Draw"] = 0x3557237DFD409A4D,                                  // VEF 1.7 VEF.dll, DLL of 2026-12-12
			["VEF.Apparels.CompShieldBubble:CompAllowVerbCast"] = 0x24BE79EB5AD8E038,                    // VEF 1.7, 2026-12-12
			["ZCB.BackstoryReplacementPatch:Postfix"] = 0x09102092F88BEC1B,                                // Childhood Backstories 1.7 DLL of 2026-10-25 21:37
			["ZCB.ZCBackstoryDef:IsAcceptable"] = 0x7D3BF4CD4DE2E581,
			["AlteredCarbon.AC_Utils:IsEmptySleeve"] = 0x22D013499DE9F5AD,                                // Altered Carbon 2 1.6 DLL, 2026-10-29
			["HospitalityCasino.JobGiver_PlaySlotMachines:TryGiveJob"] = 0x886CDC4608E3C02D,                 // Casino 1.7, 2026-11-05
			["HospitalityCasino.VendingMachineJobHelper:InsertCoin"] = 0xDD3ACDA377763174,                   // Casino 1.7, 2026-11-06
			["HospitalityCasino.CompVendingMachine:CompInspectStringExtra"] = 0x4C16897C23044EC3,            // Casino 1.7, 2026-11-06
			["Caveworld_Flora_Unleashed.FruitingBody:get_LabelMouseover"] = 0xB098C8B9BC3CE626,                 // Biomes! Caverns 1.7, 2026-10-20
			["Caveworld_Flora_Unleashed.GenCaveFungusReproduction:TryGrowMycelium"] = 0x614612774F447421,         // Biomes! Caverns 1.7, 2026-10-20
			["ilyvion.LoadingProgress.StartupImpact.ModInfoList:GetModInfoFor"] = 0x09719EA6A4D272AF,          // Loading Progress 1.7 (0.21.4), DLL of 2026-12-20
			["Inventory.BWM_DoWindowContentsPatch_Patch:Transpiler"] = 0x1208A46933A47D41,                     // Loadout Compositing 1.7, 2026-10-28
			["Inventory.BWM_DoWindowContentsPatch_Patch:ShouldCountAway"] = 0xA22693055B6314E7,                // Loadout Compositing 1.7, 2026-10-28
			["Inventory.LoadoutManager+<>c__DisplayClass26_0:<PawnsFor>b__0"] = 0x38A0852441BA634B,            // Loadout Compositing 1.7, 2026-12-01
			["ImprovedWorkbenches.RecipeWorkerCounter_CountProducts_Detour:CountProducts"] = 0x34A61E9751B6553B, // BWM 1.7 Waylith, 2026-12-01
			["ImprovedWorkbenches.BillConfig_DoWindowContents_Patch:DrawFilters"] = 0x9EC9048AEF0F485C,        // BWM 1.7 Waylith (Debug build), 2026-11-15
			["ImprovedWorkbenches.Main:GetMaxBills"] = 0xE0E16C6BDC79D335,
			["Verse.GenUI:GetSizeCached"] = 0x58F9DDE35AF23186,                                           // game 1.7, 2026-12-10 (size cache per font)
			["Verse.GenUI:ClearLabelWidthCache"] = 0x61893616AA075DB8,
			["NiceBillTab.TabBillsDrawer:GetIconInternal"] = 0xD4240C9D81EB912B,                               // Nice Bill Tab 1.7, 2026-12-08
			["NiceBillTab.TabBillsDrawer:IsAnyColonistWorkingOnBill"] = 0x03A5C3390A9D2C82,                   // same DLL (active bill: mechs and slaves too)
			["ImprovedWorkbenches.BillCopyPaste:CanWorkTableDoRecipeNow"] = 0xC64DF5FD08916B34,
			["ImprovedWorkbenches.BillConfig_DoWindowContents_Patch:DrawWorkTableNavigation"] = 0xCD24E921595CA15E,
			["VanillaRacesExpandedSanguophage.JobGiver_GetCorpseHemogen:TryGiveJob"] = 0x00285EA300E503C6,   // VRE Sanguophage 1.6 build, 2026-10-01
			["ModSettingsFramework.PatchOperationSliderFloat:ApplyWorker"] = 0x30464CCBE8131A26,              // VEF 1.7 0ModSettingsFramework.dll, 2026-12-10 01:29
			["ModSettingsFramework.PatchOperationSliderInt:ApplyWorker"] = 0x031CF8263F57C9FC,
			["TD_Enhancement_Pack.Alert_Deterioration:get_DeterioratingThings"] = 0x8688253F003CA978,       // TD Enhancement Pack 1.7, 2026-11-12
			["TD_Enhancement_Pack.Alert_Deterioration+<get_DeterioratingThings>d__1:MoveNext"] = 0x95405C5EC985CBB7,
			["TD_Enhancement_Pack.SkillLearningIndicator:LabelLearning"] = 0x8181B612024A371A,             // TD Enhancement Pack 1.7, DLL of 2026-10-22
			["UIRethemed.ColonistCard.Glance:DrawSkill"] = 0x19FDB15C64B37683,                             // UI Rethemed - Colonist Card 1.7, DLL of 2026-12-15
			["VanillaQuestsExpandedAncients.Building_PneumaticTubeLaunchPort:Deliver"] = 0x824DD22872D97BE7, // VQE Ancients 1.6 build, DLL of 2026-10-06
			["VanillaQuestsExpandedAncients.Window_GeneChoice:DoWindowContents"] = 0x1AD9A71ABB4E3F70,
			["VanillaQuestsExpandedAncients.Building_ArchogenInjector:ApplyFacilityModifiers"] = 0x05F326E930957B81,
			["RimWorld.Toils_LayDown:ApplyBedThoughts"] = 0x05831BF20125AA87,                              // game 1.7, 2026-12-07
			["Hospitality.Patches.Toils_LayDown_Patch+ApplyBedThoughts:Replacement"] = 0xD9D1F434E55858E9, // Hospitality 1.7, 2026-12-07
			["Verse.PawnRenderTree:ShouldAddNodeToTree"] = 0x7B2D14633DCF1DD9,                            // game 1.7, 2026-12-07 (face hediffs on FA-off races)
			["FacialAnimation.FacialAnimationModSettings:ShouldDrawRaceXenoType"] = 0x2A786E6D0038E663,   // Facial Animation 1.7, 2026-12-07 (called, not patched)
			["SkilledRefueling.HarmonyPatches:GetRefuelDuration"] = 0xFE59863C2B492B65,                    // Skilled Refueling 1.7, DLL of 2026-11-09
			["SkilledRefueling.RefuelingUtility:RefuelingSpeedForPawn"] = 0x302D7899D7E9DF65,
			["ModernNeedsTab.Patch_Pawn_JobTracker_EndCurrentJob:Prefix"] = 0xDD06E10633A7F9FC,             // Modern Needs Tab, 2026-11-05
			["CommonSense.Patches.ThingMaker_MakeThing_CommonSensePatch:Postfix"] = 0x72C182F75A5407C1,     // Common Sense 1.7 build, 2026-12-06 21:04 (patches moved to CommonSense.Patches)
			["CommonSense.Utility+<>c__DisplayClass21_0:<CleanFilthToil>b__0"] = 0x856FAADAD8B68971,
			["CommonSense.Utility+<>c__DisplayClass21_0:<CleanFilthToil>b__1"] = 0xE986308FE0DF7FD8,
			["CommonSense.OpportunisticTasks:Cleaning_Opportunity"] = 0x9206B1590133AC68,
			["HaulersDream.CompositableLoadoutsCompat:InitKeepApi"] = 0x3F15140E9ED2D991,                    // Hauler's Dream 1.6 build, 2026-11-05
			["HaulersDream.CompositableLoadoutsCompat:LoadoutWantedUnits"] = 0x89C4B3F40C058F43,
			["HaulersDream.InventoryShare:AddSharableStacksForBill"] = 0x787053FD33B7A5CC,                  // Hauler's Dream 1.6 build, 2026-11-18 (shares other pawns' inventory stacks that only its batch job can take)
			["HaulersDream.Patch_WorkGiver_DoBill_BatchRoute:Postfix"] = 0x68D751AC01408D90,
			["HaulersDream.HaulersDreamGameComponent:IsBatchBill"] = 0xE9C4F6DDB9AA9D92,
			["HaulersDream.CraftBatchPlanner:CanPawnBatch"] = 0xDAC66B7918CEFF27,
			["HaulersDream.StorageCommitments:IsDelivering"] = 0xB2A8CC7128220022,                           // Hauler's Dream 1.24.0 (1.6 build), 2026-08-10
			["HaulersDream.Alert_CannotUnloadInventory:Evaluate"] = 0x976491A9A63822D1,                       // Hauler's Dream 1.6 build, 2026-11-18
			["HaulersDream.SharedInventoryApproach:MaybeApproach"] = 0xC4CDEDBB3FBEAFB1,                      // Hauler's Dream 1.6 build, 2026-11-28
			["UIRethemed.Quests.RewardTiles:Of"] = 0xB224BEE3491FB587,                                 // UI Rethemed - Quests 1.7, 2026-11-15 11:06
			["UIRethemed.Core.Theme:LabelTruncated"] = 0xA2F9D930BAA8323E,                             // UI Rethemed - Core 1.7, DLL of 2026-12-07 (quest reward quality colours)
			["UIRethemed.Core.Theme:Label"] = 0x57DAA849FE5925A2,                                    // UI Rethemed - Core 1.7, DLL of 2026-12-07 (single-line text cut at the edge)
			["UIRethemed.Core.HoverCard:Register"] = 0x0E95C96EBD40941F,
			["HaulersDream.InventorySurplus:KeepCountOf"] = 0x04CE467AFB2AB712,                                 // Hauler's Dream 1.6 build, 2026-11-11
			["SmartMedicine.StockUpUtility:StockUpCount"] = 0x6CFF64A881BBB050,                                   // (Pawn, ThingDef) overload, Smart Medicine 1.7, 2026-11-11
			["HaulersDream.StorageCommitments:get_InsideSpaceScan"] = 0x212C16560ED8173E,                     // Hauler's Dream 1.6 build, 2026-11-06
			["HaulersDream.JobDriver_UnloadHauledInventory:FindTargetOrDrop"] = 0x124B6AF8B6F91AFF,
			["HaulersDream.JobDriver_UnloadHauledInventory+<>c__DisplayClass15_0:<FindTargetOrDrop>b__0"] = 0xF8A1275757B89E49,
			["HaulersDream.JobDriver_UnloadHauledInventory:FirstUnloadableThing"] = 0x9AADA746A86DBCC6,          // Hauler's Dream 1.6 build, 2026-12-08 (dead tracked entries)
			["HaulersDream.JobDriver_UnloadHauledInventory:ResolvedDestinationDistanceSq"] = 0x882625826430533B,
			["KanbanStockpileContinue.KanbanStockpileAPI:TryGetSettings"] = 0xFB4378E38CFA29D3,               // Kanban Stockpile Continue 1.6 build, 2025-08-12
			["KanbanStockpileContinue.KSUtil:CountStoredSimilarStacks"] = 0x0D6509A3EE0A8A5F,
			["KanbanStockpileContinue.KSUtil:IsSimilarStack"] = 0xA9EA56B4765CDEAF,
			["KanbanStockpileContinue.KSUtil:BuildSslExcessSet"] = 0x3D125057D3A69CBC,
			["KanbanStockpileContinue.KSUtil:CanStackIntoExistingAt"] = 0xF87B869A158931DE,                   // Kanban Stockpile Continue, 2026-11-22 (no top-up while over the similar stack limit)
			["KanbanStockpileContinue.StoreUtility_NoStorageBlockersIn_Patch:Postfix"] = 0x7FD096833D7C8C63,
			["KanbanStockpileContinue.KSUtil:TryGetStackRefillThresholdDesired"] = 0x69314DD6A97896DF,        // Kanban Stockpile Continue, 2026-11-22 (top-up beside a stack at its stack size)
			["KanbanStockpileContinue.ThingUtility_TryAbsorbStackNumToTake_Patch:Prefix"] = 0xF7BD60C3EE8443FA,
			["KanbanStockpileContinue.WorkGiver_RemoveExcessFromKanban:HasJobOnThing"] = 0x2F571A215357C57E,   // 2026-11-18 (remove-excess checks in sync)
			["KanbanStockpileContinue.WorkGiver_RemoveExcessFromKanban:JobOnThing"] = 0x6513C113A9741404,
			["KanbanStockpileContinue.KanbanStockpileAPI:InvokeExcessRemoved"] = 0xDEEB48913A6ABFF4,
			["KanbanStockpileContinue.StorageSettings_CopyFrom_Patch:CopyFrom"] = 0x03124597F110B0CD,         // 2026-11-22 (ownerless storage settings no longer share one Kanban slot)
			["KanbanStockpileContinue.StorageSettings_ExposeData_Patch:Postfix"] = 0x1C02896D5C8FB951,
			["TooManyMods.Compat_MerchantGuild_TradeArrivalOption:.cctor"] = 0x8DD5B3B38F9ACDDF,              // TMM VFEM2_VF.dll, 2026-01-24 (built for Vehicle Framework 1.6)
			["RimPacts.WorldComponent_RimPacts:ApplyProtectionFailure"] = 0xB370425BA8483DE8,                  // RimPacts 1.7, 2026-11-17 (no route check)
			["RimPacts.WorldComponent_RimPacts:IsProtectedByTradePact"] = 0x786746778135B518,
			["RimPacts.WorldComponent_RimPacts:ForceExpoParty"] = 0xF258884A1E73FC6E,                          // RimPacts 1.7, 2026-11-17
			["SensibleBedOwnership.Patch_Pawn_Ownership_get_OwnedBed:Prefix"] = 0x696E7432D36527D8,       // SBO 1.6 build, 2026-11-05
			["SensibleBedOwnership.Utility:GetMainBed"] = 0xAE5863A6DF81EAD6,                                // (Pawn) overload
			["SensibleBedOwnership.Utility+<>c:<GetMainBed>b__16_0"] = 0xAF4D8C424B841E39,                   // its lambdas: b.Map.IsPlayerHome, b.Map.uniqueID x2
			["SensibleBedOwnership.Utility+<>c:<GetMainBed>b__16_1"] = 0x1D302CAA9DBAE5A2,
			["SensibleBedOwnership.Utility+<>c:<GetMainBed>b__16_2"] = 0x1D302CAA9DBAE5A2,
			["SensibleBedOwnership.Utility:AllAssignedBedsAndDeathrestCaskets"] = 0x8560CE17C9797D18,
			["VEF.Buildings.CompRandomBuildingGraphic:ChangeGraphic"] = 0xD95B2F6712008EAD,                  // VEF 1.7, 2026-12-12
			["VEF.Weapons.TeslaProjectile:Impact"] = 0x2877259552046754,                                       // VEF 1.7, 2026-11-18 (tesla fire follows vanilla ignition rules)
			["AdaptiveStorage.StorageGraphicWorker:GetGraphicFor"] = 0x2899906440FC5118,                     // ASF 1.6 build, 2025-11-12
			["RimPacts.WorldComponent_RimPacts:DismissExilePawn"] = 0xDA6EB5C1167E2B11,                        // RimPacts 1.7, 2026-11-17 (ForcefullyKept/Spawned guards; still no successor)
			["PrisonerRealism.JobGiver_CleanCell:ShouldClean"] = 0x20D8FF9BEBF7F2F0,                          // Prisoner Realism 1.7, 2026-12-04 01:41 (pawn param + CanReserve added, still Home area only)
			["CleaningAreaRelaunched.CleaningAreaRelaunched_Util:GetCleanArea"] = 0xD9B02D52DE61B82C,          // CAR 1.6 build, 2025-11-12
			["aRandomKiwi.HFM.JobGiver_AnimalHunt:TryGiveJob"] = 0x865CBA567579063A,                            // Hunt For Me 1.6 build, 2025-12-25
			["Merthsoft.DesignatorShapes.Shapes.FloodFill:IsStructure"] = 0x01F3F2D215BA16DB,                 // Designator Shapes 1.7, 2026-11-02
			["VanillaSocialInteractionsExpanded.Thought_CuredMyFriend:get_LabelCap"] = 0xF477C9F6906F455E,   // VSIE 1.7, 2026-11-06
			["VanillaSocialInteractionsExpanded.VSIE_Utils:HaveNoticedTale"] = 0x006E2ED82BADE12D,
			["VanillaSocialInteractionsExpanded.InteractionWorker_Teaching:Interacted"] = 0x44695C314070FC12,
			["YayoAnimation.HarmonyPatches.PawnPatches.ParallelGetPreRenderResultsPatch:DataFor"] = 0x70EEFE43592C82C3, // Flourish Everyday 1.7, 2026-10-25
			["Flourish.Everyday.JobAnimationWorker_Anchored:Evaluate"] = 0x817B489F5395FF01,                // Flourish Everyday 1.7, 2026-10-25
			["VFETribals.FactionUIUtility_DoWindowContents_Patch:Postfix"] = 0x8824F2B542A8AC6E,             // VFE Tribals 1.6 build, 2026-10-14
			["UIRethemed.Factions.FactionsTab:Themed"] = 0x2C28E9ECF64A340C,                               // UI Rethemed - Factions 1.7, DLL of 2026-11-23 10:30
			["UIRethemed.Core.CoreWidgets:Button"] = 0x804BFB694C25E5B4,                             // UI Rethemed - Core 1.7, DLL of 2026-12-07
			["UIRethemed.Core.CoreWidgets:Icon"] = 0x242991C852C8CEA4,
			["UIRethemed.Core.CoreWidgets:ButtonWidth"] = 0x4F0F08296758C477,
			["UIRethemed.Factions.ModCompat:get_HeaderButtonsWidth"] = 0x89EA6B5602E230B4,
			["UIRethemed.Core.HoverCard:LineHeight"] = 0x193F2B12D95CDF71,                        // UI Rethemed - Core 1.7, DLL of 2026-12-07 (moved from Inspector Tabs 2026-11-19)
			["UIRethemed.Core.HoverCard:DrawGroup"] = 0xF8B08F02DFC3DE4B,
			["UIRethemed.Core.HoverCard:GroupBodyWidth"] = 0x8996D6D1708F6882,
			["UIRethemed.Core.HoverCard:AddText"] = 0x1220C4099FC24312,
			["UIRethemed.Core.Theme:StatLine"] = 0x177091D7908A9692,
			["UIRethemed.Core.Theme:HoverGlow"] = 0xE649D09F5003059B,
			["UIRethemed.InspectorTabs.GearTab:RefreshVacuumGauge"] = 0xDA5E588959DC72AE,                // UI Rethemed - Inspector Tabs 1.7, DLL of 2026-11-21 04:39
			["UIRethemed.InspectorTabs.GearTab:SlotLabel"] = 0x4CAA6D066E5F5A63,
			["UIRethemed.InspectorTabs.GearTab:BuildThingCard"] = 0x2F5B8B0CFEC6AF7C,                 // gear hover card subtitle, 2026-11-16
			["UIRethemed.InspectorTabs.GearTab:VanillaSlotFor"] = 0x0D76959E52BFCF5E,
			["UIRethemed.InspectorTabs.GearTab:DrawStatsPanel"] = 0x31D4F335ADEB05C5,
			["UIRethemed.InspectorTabs.GearCompareWindow:Contents"] = 0xCD9B57BD83B78EF8,             // compare side colours, 2026-11-20
			["UIRethemed.InspectorTabs.GearCompareWindow:Row"] = 0xB501AB2CC0E9D121,
			["SmartMedicine.Dialog_StockUp:<DoWindowContents>b__10_0"] = 0x287F2659618CDD5B,        // Smart Medicine - Continued 1.7, 2026-11-08 (DLL of 2026-11-02)
			["Verse.AI.HaulAIUtility:PawnCanAutomaticallyHaul"] = 0xAED1076575F4B98C,                            // game 1.7.5011, 2026-11-16
			["RimWorld.JobGiver_DropUnusedInventory:Drop"] = 0x47CC9F9E73B4C72B,                                  // game 1.7.5000, 2026-11-09
			["RimWorld.PawnGroupKindWorker_Normal:CanGenerateFrom"] = 0xEFA4B7C77C6A95E4,                       // game 1.7.5011, 2026-11-16
			["RimWorld.PlaceWorker_ShowTurretRadius:AllowsPlacing"] = 0x1DE44A174368B2DD,                       // game 1.7.5013, 2026-11-18
			["RimWorld.JobDriver_Reading:ReadBook"] = 0xAEF9E51B80CC6EEE,                                         // game 1.7.5011, 2026-11-16
			["LivingBonds.JobDriver_FamilyReading:MakeNewToils"] = 0x4AE3E183F4BB22C3,                           // Living Bonds 1.7
			["LivingBonds.JobDriver_FamilyReading:MakeNewToils/MoveNext"] = 0x1A91369658B0019E,                 // Living Bonds 1.7, DLL of 2026-11-29 13:50 (book now fetched from its holder, shelf included; read still ends in PlaceHauledThingInCell)
			["RimWorld.JobDriver_Reading:Notify_Starting"] = 0xE0735826DDAB7C03,                                  // game 1.7.5011, 2026-11-16
			["AlphaBooks.JobDriver_ReadAlphaBook:Notify_Starting"] = 0x8C0A0B7B7171326B,                          // Alpha Books 1.6 DLL of 2026-07-22
			["AlphaBooks.AlphaBooks_Dialog_ManageReadingPolicies_PolicyGlobalFilter_Patch:ModifyPolicyFilter"] = 0xE16A4D675CCAD785, // Alpha Books 1.6 DLL of 2026-07-22
			["RimWorld.Dialog_ManageReadingPolicies:get_PolicyGlobalFilter"] = 0x155C098A3E4E1C19,                // game 1.7.5014, 2026-11-23
			["AlphaBooks.ReadingOutcomeDoer_Text:DoesProvidesOutcome"] = 0x246DB32A470C6230,                      // Alpha Books 1.6 DLL of 2026-07-22
			["Verse.BookUtility:TryGetRandomBookToRead"] = 0x23C46AF7A924AE55,                                    // game 1.7.5014, 2026-11-23
			["SmartMedicine.FindBestMedicine:Find"] = 0x5C207A8C7B0E5F6A,                                        // Smart Medicine - Continued 1.7, 2026-11-12
			["SmartMedicine.StockUpUtility:StockingUpOn"] = 0xE47440ED851F08C2,                                   // (Pawn, Thing) overload, Smart Medicine 1.7, 2026-11-09
			["SmartMedicine.JobGiver_StockUp+<>c__DisplayClass0_0:<Skip>b__1"] = 0x9F855ED928B8B31C,              // Smart Medicine - Continued 1.7, 2026-12-07 (surgery clause of Skip)
			["Unburned.Pretty_Patch:Prefix"] = 0xE153E3D01BE0AC50,                                                // Unburned 1.7, 2026-11-09
			["VEF.Weapons.MeleeReachCombatUtility:IsVanillaMeleeAttack"] = 0x84915C541E810137,                    // VEF 1.7, 2026-11-16
			["SmarterVisitors.Trigger_TicksPassed_ActivateOn:Prefix"] = 0xEA4FA1B085907595,     // Smarter Visitors 1.7.0, 2026-11-08
			["SmarterVisitors.SmarterVisitors:SetDelayValue"] = 0x08060C0803A87391,                 // Smarter Visitors 1.7.0 (visitor questions as letters)
			["Hospitality.IncidentWorker_VisitorGroup:AskForSafety"] = 0x892BC7E79158842B,            // Hospitality 1.7, DLL of 2026-11-20 21:09 (visitor questions as letters)
			["Hospitality.IncidentWorker_VisitorGroup:SpawnGroup"] = 0x7BE71034FF731D80,
			["Hospitality.IncidentWorker_VisitorGroup:MaybeRevisit"] = 0x23996E30E276751D,
			["Hospitality.IncidentWorker_VisitorGroup:GetSpawnDirection"] = 0x8A0B1B4B83F5FB7D,
			["Hospitality.Hospitality_MapComponent:RefuseGuestsUntilWeHaveBeds"] = 0x261DB3C7B0ACC899,
			["StylishDialogs.CollageSettings:OpensOnArrival"] = 0x31D947C90CF84EF9,                  // Stylish Dialogs 1.7, DLL of 2026-12-06 21:03 (Notice category gates visitor question letters)
			["UIRethemed.MainBar.MenuWindow:Face"] = 0xA350417FDC590BE9,                               // UI Rethemed - Main Bar 1.7, DLL of 2026-12-19 15:39 (speed tile prefix on Click: Toggle also opens flyouts on hover)
			["UIRethemed.MainBar.BarControls:ReadoutFace"] = 0xD40BD983A2FBA4C9,
			["UIRethemed.MainBar.BarControls:Click"] = 0x4EA25D22B4C5CA28,
			["UIRethemed.MainBar.BarControls:SetSpeed"] = 0x423787BA738509BB,
			["AdaptiveMealBill.AdaptiveRecipeSelection:RecoverRecipe"] = 0x62FA21FEB38C0B91,             // AdaptiveMealBill 1.7, DLL of 2026-11-08
			["UIRethemed.InspectorTabs.CareSwitchDef:For"] = 0x89A4F052709A94C2,                        // UI Rethemed - Inspector Tabs 1.7, DLL of 2026-11-21 04:39
			["AutoExtractGenes.Utils:GetAutoExtractGenesComponent"] = 0x41DC32D5B21682AC,                // AutoExtractGenes 1.7, DLL of 2026-11-08
			["ColonyManagerRedux.Manager:FinalizeInit"] = 0x8B09360C156DCDBD,                           // Colony Manager Redux 0.27.0, DLL of 2026-12-20
			["VFEF.CompScaresAnimals:ScareAnimals"] = 0xA4407F9189E92650,                               // VFE Farming (1.6 DLL), 2026-11-13
			["VanillaFurnitureExpandedFactory.Building_Conveyor:TryDumpItem"] = 0x5B9EDCBDDDB0391C,      // VFE Factory 1.7, DLL of 2026-12-04
			["RimWorld.ColonistBarColonistDrawer:DrawGroupFrame"] = 0x04FCC7C113848BF8,                           // game 1.7.5014, 2026-11-21 (no group frame)
			["VanillaFurnitureExpandedFactory.Building_Conveyor:SelectNextOutput"] = 0xFCECC192976FEFA2, // VFE Factory 1.7, DLL of 2026-12-04
			["VanillaFurnitureExpandedFactory.Building_Conveyor:CanTransferToStorage"] = 0xA0B0D1126A957813, // VFE Factory 1.7, DLL of 2026-12-04 (Kanban max stack)
			["VanillaFurnitureExpandedFactory.Building_Conveyor:GetDumpCapability"] = 0x5221A8F48555D567,
			["VanillaFurnitureExpandedFactory.Building_Conveyor:CompleteTransfer"] = 0x8C6A7973D99EF09D,
			["VanillaFurnitureExpandedFactory.Building_Conveyor:TryAdd"] = 0xE966BFAE8AC5F1CD,
			["VanillaFurnitureExpandedFactory.Building_Conveyor:CanAcceptItem"] = 0xF3A7D36C6F9DC050,
			["VanillaFurnitureExpandedFactory.Building_Conveyor:TransferItemTo"] = 0xCFDC43F2619681D5,
			["VanillaFurnitureExpandedFactory.Building_Conveyor:CanTransferToTarget"] = 0x1E880860FD62572C,
			["VanillaFurnitureExpandedFactory.Building_Conveyor:CanStackWithAny"] = 0xFB49FAB0301CD932,
			["EPrimeReadouts.GameCounts:AccumulateMap"] = 0x255B59E8018120AB,                           // EPrime's Readouts 1.7 DLLs, 2026-12-02 (belt stock; first 2026-11-21)
			["EPrimeReadouts.Core.CountAccumulator:AddSearch"] = 0xE69747BE857794A9,
			["Flourish.AnimEventWorkers:HasMuzzle"] = 0x75531E1DC71219AB,                               // Flourish - Combat Animations 2.1.5
			["SmartDeconstruct.SmartDeconstructMod:getDesignation"] = 0x53C1CCCAD3316AC2,               // Smart Deconstruct 1.7
			["UIRethemed.Notifications.StatusRow:Draw"] = 0xB549FE1D13FD9FC6,                               // UI Rethemed - Notifications 1.7, 2026-11-17 12:21 (hover card and motion now in Core)
			["UIRethemed.Notifications.StatusRow:WidthFor"] = 0x42F95E7EEE9FBF57,
			["UIRethemed.Notifications.NotificationStyles:Resolve"] = 0xC387093A90BF6276,
			["UIRethemed.Notifications.Placement:ColumnX"] = 0x528ECB696ED32DC5,
			["UIRethemed.Notifications.Placement:get_Position"] = 0x6ECF29967B065DAD,
			["UIRethemed.Core.ThemeMotion:Hover"] = 0xCCC3FB18C99CD8DE,
			["UIRethemed.Notifications.Patch_Messages_MessagesDoGUI:Transpiler"] = 0xACDFE60062D64E45,
			["UIRethemed.Core.HoverCard:Region"] = 0x9571B3DB6ACA879E,
			["UIRethemed.Core.HoverCard:DrawPlaced"] = 0xB4042FCFFBD54522,
			["UIRethemed.Core.HoverCard:PlacedSize"] = 0x972631D9367C7836,
			["UIRethemed.Notifications.Placement:BesideX"] = 0xA31E5B2DD1029F38,
			["UIRethemed.Notifications.SectionHeading:Shows"] = 0x2740117698D12DDF,
			["UIRethemed.Notifications.SectionHeading:Folded"] = 0xC7065D0A7B1CD8EF,
			["UIRethemed.Notifications.SectionHeading:Draw"] = 0xCA9F5C678C3AA859,
			["UIRethemed.Notifications.SectionHeading:WidthFor"] = 0xA1BE6F33F29BE815,
			["UIRethemed.Notifications.SectionHeading:NameOf"] = 0xBCAEC681B6AFC289,
			["UIRethemed.Notifications.SectionHeading:IconOf"] = 0xF5B3C0AB9B44F4CD,
			["UIRethemed.Notifications.HudColumn:get_Shared"] = 0x988034E20B11195F,
			["UIRethemed.Notifications.SectionHeading:Unseen"] = 0xA710391DF5DC70F6,
			["UIRethemed.Notifications.SectionHeading:See"] = 0xABAB28BB887E4745,
			["UIRethemed.Notifications.SectionHeading:get_WidestName"] = 0x2CA55410024AF00B,
			["UIRethemed.Notifications.Placement:TopStart"] = 0x1283484B910AD543,
			["UIRethemed.Notifications.FoodReadout:Read"] = 0x88BE6BB779CEDD47,                          // UIR Notifications 1.7, 2026-11-17
			["UIRethemed.Notifications.FoodReadout:Draw"] = 0xB37E72516A5FF8D3,
			["UIRethemed.ColonistCard.InfoList:Defer"] = 0xA6C973D7AD3AEB55,                            // UIR Colonist Card 1.7, DLL of 2026-12-15
			["UIRethemed.ColonistCard.InfoList:DrawRow"] = 0xE1BA4E23C5784315,                          // UIR Colonist Card 1.7, DLL of 2026-12-15
			["AutoCastSpecialistCommands.AutoCastToilInjector:Inject"] = 0x68EDEC90F35FF797,             // Auto-Cast Specialist Commands 1.7, 2026-10-12
			["AutoCastSpecialistCommands.Patch_JobDriver_Mine_MakeNewToils:Postfix"] = 0x9FAC641C9EE82C39,
			["AutoCastSpecialistCommands.Patch_Pawn_GetGizmos:GizmoOnGUIPrefix"] = 0xDA6444EC5E5D0564,
			["AutoCastSpecialistCommands.Patch_Pawn_GetGizmos:GizmoOnGUIPostfix"] = 0xEAEA3D4FF6046A94,
			["ReplaceLib.Utils:RecipeUsersAreSame"] = 0xF3B4168D7D0AA822,                               // ReplaceLib 1.6 DLL (loaded on 1.7), 2025-11-23
			["ReplaceLib.Utils:ProcessRecipes"] = 0x40D2BD58300965B3,
			["UsefulMarks.Dialog_NamePawn_DoWindowContents_Patch:Postfix"] = 0xF33AD5F31EB56B3B,        // Useful Marks 1.7, DLL of 2026-10-22
			["UsefulMarks.Patch_MainTabWindow_Inspect_DoInspectPaneButtons:Prefix"] = 0xD2A3A440ED802D16,
			["AlteredCarbon.JobGiver_Reload_TryGiveJob_Patch:Postfix"] = 0xAA1E07B7E7346A11,             // Altered Carbon 2 1.6 DLL, 2026-10-29
			["AlteredCarbon.FloatMenuOptionProvider_ChargeCuirassierBelt:GetSingleOptionFor"] = 0x5D80BB0A8B440A5E,
			["IdeologyPatch.LookChangeDesiredFix.LookChangeDesiredUtility:CanUseStyle"] = 0x59A806A930DD6F06, // 1trickPwnyta's Ideology Patch 1.6 DLL, 2026-11-21
			["UIRethemed.ColonistCard.Card:get_ThemingHeader"] = 0xE0BB7E0F75774563,                     // UI Rethemed - Colonist Card 1.7, 2026-11-15 03:21
			["UIRethemed.ColonistCard.Card:NextHeaderSlot"] = 0xAEE7C5E3526C174D,                        // the (bool order) overload, DLL of 2026-12-05
			["TD_Enhancement_Pack.JumpToSelection:Postfix"] = 0x596F21452BB436ED,                         // TD Enhancement Pack - Continued 1.7, DLL of 2026-10-22 (eye button tooltip)
			["DOORAJP.ColonyKit.InfoButtons:DrawInspect"] = 0x2A14F07E5859D192,                                   // Colony Tabs Framework 1.7, DLL of 2026-11-29 13:50 (Catalog "C" button)
			["DOORAJP.ColonyKit.InfoButtons:DrawCard"] = 0xF2DB3CE36660219B,
			["UIRethemed.InfoCard.InfoCardWindow:TitleTools"] = 0xA3EE8CB5304D5C02,                                // UI Rethemed - Info Card 1.7, DLL on disk 2026-12-12 13:51
			["UIRethemed.InfoCard.InfoCardWindow:Themed"] = 0x74C82F9678B65B24,
			["UIRethemed.ColonistCard.Card:LaidOutHeight"] = 0x9D095923820A1081,                       // UI Rethemed - Colonist Card 1.7, DLL of 2026-12-15 (short card for several selected things)
			["UIRethemed.ColonistCard.Card:Several"] = 0x9C8BE4E73BBE888F,
			["UIRethemed.ColonistCard.SelectionCard:Rows"] = 0xB142FC818CE1CDC9,
			["UIRethemed.Architect.DetailsPanel:Header"] = 0xEB22DB607D0A5181,                         // UI Rethemed - Architect 1.7, DLL of 2026-12-11 (names on two lines)
			["UIRethemed.Architect.DesignatorGrid:FitName"] = 0x96B6CEDE3EA97814,
			["UIRethemed.Architect.ArchitectTab:Opened"] = 0x0EE6F0944B02FFF8,                         // UI Rethemed - Architect 1.7, DLL of 2026-12-02 (groups folded on first open)
			["Hospitality.JoyGiver_BuyStuff:CanEat"] = 0x304D1E10604FFCD2,                           // Hospitality 1.7
			["Hospitality.JoyGiver_BuyStuff:Qualifies"] = 0xB8921C6506227CE6,                        // Hospitality 1.7
			["Verse.Pawn_HealthTracker:CheckForStateChange"] = 0xBB8D610792BFD123,                    // game 1.7.5014 (Non Uno Pinata manipulation weapon drop)
			["OgRepairGear.WorkGiver_OgRepairGear:NonScanJob"] = 0xC0EC7B2547B37999,                  // [Og] Repair Your Gear 1.6 DLL of 2026-04-20
			["RimWorld.JobGiver_OptimizeApparel:TryGiveJob"] = 0xC99AA5DB6B52485C,                    // game 1.7.5014, 2026-11-24 (Repair Your Gear before apparel swap)
			["RimWorld.Bill_Production:ShouldDoNow"] = 0xC5F774E7644272DA,                           // game 1.7.5014, 2026-11-20 (bill count cache)
			["Inventory.BillUtility:Satisfied"] = 0xAC4273F963D8D1D6,                                // Loadout Compositing 1.7, 2026-11-22 (bill count cache, per-tag bills)
			["Verse.Pawn:SpawnSetup"] = 0xE3AFA9B093E7628A,                                           // game 1.7.5014, 2026-11-23 (bill count cache dropped when colonists arrive)
			["VanillaGravshipExpanded2.WarcomputerHelper:ApplyForcedMissRadiusBuffs"] = 0x59345DBD60F3518F, // Vanilla Gravship Expanded - Chapter 2 1.7, 2026-11-22
			["VanillaPsycastsExpanded.MeditationUtilities:CanUnlock"] = 0xAAD297797DD98D60,                 // VPE 1.7 DLL of 2026-12-04 (Dignified lock asks for next-title honor)
			["VanillaPsycastsExpanded.Hediff_PsycastAbilities:ChangeLevel"] = 0x577BD1D77EFCE296,         // (int, bool) overload, VPE 1.7 DLL of 2026-12-04 (no psylink letter for BGI's throwaway pawn)
			["TooManyMods.TMM_VPE_FirstPsylink_InitPatch:Postfix"] = 0xA7A50097E719449A,                 // TMM PathUnlockOnFirstPsylink.dll of 2026-01-27 (no first-psylink letter for obelisk duplicates)
			["Genderbending_CorruptedObelisk.GenderedPawnDuplicatorUtility:TryAddBloodRelation"] = 0x8A810DEE09B6EF86, // GCO DLL of 2026-12-05 (fingerprint only: adds the relation before the copy turns hostile; new EnableDuplicateRelation setting, still no faction check)
			["RimWorld.AnomalyUtility:TryDuplicatePawn"] = 0x83D3AA9246A7FC7E,                         // game 1.7.5028, 2026-12-03 (hostile copies lose GCO's duplicate relation)
			["LegendaryBoss.EnemyHealthBarManager:ShouldShowBarFor"] = 0xCBBBA2A2D6FF7437,              // Legendary Boss 1.7 DLL of 2026-10-22 (no enemy health bar on captives)
			["VREArchon.PawnsArrivalModeWorker_ArchonRaidArrival:Arrive"] = 0x25485622B881EDD8,         // VRE Archon, DLL of 2026-03-21 (both spawn loops index the full list)
			["QuietWonders.QWLife:FindAsleepRooms"] = 0xB7FFE3BCD8488C00,                                      // Quiet Wonders, DLL of 2026-12-13 (room checks for awake pawns)
			["QuietWonders.QWEffects:Moths"] = 0xA22F8A8ED90E951B,                                             // Quiet Wonders, DLL of 2026-12-13 16:56 (no moths under vac barrier roofs)
			["VanillaGravshipExpanded.RoofGrid_Roofed_Patch:IsRoofedReplacement"] = 0xE1A1A084CD2D6753,       // VGE 1.7, DLL of 2026-12-04
			["VanillaLootBeams.MapComponent_VLB:MapComponentUpdate"] = 0xB6057CCBACF5C359,                // Vanilla Loot Beams, DLL of 2026-06-21 (current map only)
			["VanillaFurnitureExpandedFactory.StoreUtility_IsGoodStoreCell_Patch:Postfix"] = 0x8483DC8A9F2F59D3, // VFE Factory 1.7, 2026-11-24 (no-insert hopper in the haul list)
			["GUIPerformancePatch.GppTls:Transpile"] = 0xB2EFAEA5E503ACC6,                           // WOWGAG 1.7, DLL of 2026-12-19 (auto-undraft shortcut allows this transpiler on GetPotentialTargetsFor)
			["GUIPerformancePatch.GppTls:Transpile/MoveNext"] = 0x9A3E632BE87947BF,
			["GUIPerformancePatch.GppAtcLock17:PostRead"] = 0xA3E7183A006DD87B,                       // WOWGAG 1.7, DLL of 2026-12-19 (auto-undraft shortcut allows this postfix on GetPotentialTargetsFor)
			["GUIPerformancePatch.GppFightTarget:Pre"] = 0x627BC85D9FE4ACF8,                         // WOWGAG's Performance Patch 1.7, DLL of 2026-12-19 (still one validator.Method read each; new early outs skip unarmed pawns, turrets still read it)
			["GUIPerformancePatch.GppFightTarget:Post"] = 0x9D2970269D468BB6,
			["JobEffects.ToolAnimator:SetDrawAltitudes"] = 0x9EC6B3E2194EF8E0,                        // Show Me Your Tools - Forked, DLL of 2026-10-29 (tool height follows the pawn's own draw height)
			["JobEffects.ToolAnimator:DrawHolster"] = 0x8A6974A2FE1FA56D,
			["JobEffects.ArmRenderer:DrawArms"] = 0x95B2A54D9310BEC4,
			["Verse.Reachability:CheckRegionBasedReachability"] = 0xAA8FAA3E4073A50B,                // game 1.7.5014, 2026-11-22 (reach flood memo)
			["Verse.Reachability:QueueNewOpenRegion"] = 0xFA6B5CCF45870EFD,
			["Verse.Reachability:CanReach"] = 0x49F0BF7A57E8E1D5,
			["HospitalityCasino.VendingMachineJobHelper:GetActiveVendingMachines"] = 0xDBFC4DAEA453A8BB, // Hospitality: Casino 1.7, 2026-11-22
			["VendingMachines.VendingMachineJobHelper:GetActiveVendingMachines"] = 0xE1112F0CE73AFE00,   // Vending Machines 1.7, 2026-11-22
			["Verse.AI.HaulAIUtility:FindFixedIngredientCount"] = 0xDB64D87BE61112CD,                // game 1.7.5014, 2026-11-22 (ingredient search with nothing on the map)
			["RimWorld.WorkGiver_Scanner:PotentialWorkThingsGlobal"] = 0x085B7607B50E566B,           // game 1.7.5014, 2026-11-22 (bill work givers search their own benches)
			["RimWorld.WorkGiver_DoBill:JobOnThing"] = 0xBFD5F32AA2E1FB24,
			["RimWorld.GravshipPlacementUtility:CopyAreasIntoMap"] = 0x80877D1B750C208F,              // game 1.7, 2026-12-15
			["Verse.Area:Set"] = 0x15635A116213054F,                                                 // game 1.7, 2026-12-15
			["Verse.AreaManager:AreaManagerUpdate"] = 0x07EA9CFA0E60B1F5,                            // game 1.7, 2026-12-15
			["HaulersDream.StorageCommitments:MeasureGroupUncached"] = 0x6A776AD2EB083DFF,                   // Hauler's Dream 1.6 build, DLL of 2026-08-10 (room scan counts en-route claims)
			["HaulersDream.StorageCommitments:EnoughFor"] = 0x506577B291B666C8,                              // same; fingerprint only: the 24-stack floor the fix adds to
			["LivingBonds.LivingBondsUtility:TryFindPairOfChairs"] = 0xFC7524C50EDDA9E6,                     // Living Bonds prison chairs
			["Verse.AI.ReservationUtility:CanReserveSittableOrSpot"] = 0xB80F12CF1056F33B,                   // same; the (Pawn, IntVec3, Thing, bool) overload
			["ComfortBunny.ReceivePhoto:Render"] = 0x82A0527790AF6EDC,                               // Comfort Bunny 1.7, DLL of 2026-12-09 (camera aspect left pinned)
			["RimWorld.Bill:PawnAllowedToStartAnew"] = 0xA7610EA3E14C6F93,                           // game 1.7, 2026-12-15 (compact stove butchering is Butcher work)
			["RimWorld.JobGiver_Work:TryIssueJobPackage"] = 0x663708BE374FD9C3,
			["Verse.GenClosest:ClosestThingReachable"] = 0x0592D07128338E3C,
			["RimWorld.WorkGiver_Merge:PotentialWorkThingsGlobal"] = 0xA2B299955834B199,             // game 1.7.5014, 2026-11-22 (merge search: only stacks with a possible partner)
			["RimWorld.WorkGiver_Merge:JobOnThing"] = 0x4E24C2EF5C65893E,
			["RimWorld.FloatMenuMakerMap:GetOptions"] = 0x079A67278C8A4EEB,                          // game 1.7.5026, 2026-12-09 (right-click menu: each work giver list walked once)
			["RimWorld.FloatMenuOptionProvider_WorkGivers:ScannerShouldSkip"] = 0xF71D60725C2ADAF1,
			["RimWorld.FloatMenuOptionProvider_WorkGivers:GetWorkGiverOption"] = 0xD958C7339C661DF6,
			["RimWorld.WorkGiver_Grower+<PotentialWorkCellsGlobal>d__4:MoveNext"] = 0xF211B7FCF811DA55,
			["ReverseCommands.Tools:GetPawnActions"] = 0x9DB7D5A0C7322657,                           // Reverse Commands 1.7, 2026-12-09 (menu built once per click)
			["ReverseCommands.Selector_HandleMapClicks_Patch:Prefix"] = 0xD8637A5B788FF128,
			["ReverseCommands.MainTabsRoot_HandleLowPriorityShortcuts_Patch:Prefix"] = 0xF7F99A35F9C1FC10,
			["HaulersDream.Patch_SuppressVanillaLoadFloatMenu:Prefix"] = 0xD66495A013AFBB56,         // Hauler's Dream 1.6 DLL, 2026-12-09 (hauling check only for the two load work givers)
			["Fortified.WorkGiver_AssembleBallisticSilo:PotentialWorkThingsGlobal"] = 0x43A9B1E7BE38B7C6, // Fortified Features Framework 1.7, DLL of 2026-12-18 (silo scan with no silo on the map)
			["Fortified.WorkGiver_AssembleBallisticSilo+<PotentialWorkThingsGlobal>d__2:MoveNext"] = 0x7BF6FCF5C4CAA420,
			["Verse.GenTypes:IsSealedWithCache"] = 0xB3BE0550EBE36B58,                           // game 1.7.5014, 2026-11-20 (tick hot paths)
			["Verse.ReachabilityCache:ClearForHostile"] = 0x4ACC2844F7AC7465,
			["Verse.ReachabilityCache:AddCachedResult"] = 0xFD9B9D4C7460B43B,                     // game 1.7, 2026-11-24 (door walk skipped when no cached pawn is hostile)
			["Verse.ReachabilityCache:Clear"] = 0x68A80969B176688F,
			["RimWorld.JobDriver_Meditate:<MakeNewToils>b__16_1"] = 0xC521CC11FF0068A5,           // game 1.7.5021, 2026-12-01 (meditation fail checks every 30 ticks)
			["RimWorld.JobDriver_Meditate:<MakeNewToils>b__16_2"] = 0x21B72C4769B22BB0,
			["Verse.ReachabilityCache:ClearFor"] = 0xCDEFAC8C936C5896,
			["RimWorld.PawnRelationUtility:GetMostImportantColonyRelative"] = 0xD5E1DFE9DFE569EE,         // game 1.7.5021, 2026-11-29 (fight tick walks: tale relation list, auto-undraft, waiting shuttle)
			["RimWorld.PawnsFinder:get_AllMapsCaravansAndTravellingTransporters_Alive"] = 0x6F9651680937E784,
			["Verse.AI.AttackTargetsCache:GetPotentialTargetsFor"] = 0x2C5D157F4F560CE7,
			["RimWorld.AutoUndrafter:AnyHostilePreventingAutoUndraft"] = 0x6AD2F7A878869ABC,
			["RimWorld.CompShuttle:get_AllRequiredThingsLoaded"] = 0xA92F867AD39AED4A,
			["VanillaPsycastsExpanded.Technomancer.HaywireManager:ChangeTargets"] = 0xB821F080CCAD2303,     // Vanilla Psycasts Expanded 1.7 (auto-undraft shortcut sends haywire searchers to the game's code)
			["RimWorld.JobGiver_ShamblerFight:MeleeAttackJob"] = 0xBCCA0D91278EE04D,                       // game 1.7, 2026-12-10 (shambler fight job: one path per region and target)
			["RimWorld.JobGiver_AIFightEnemy:MeleeAttackJob"] = 0x84A96AFEEDE88CD5,
			["ApexMechanoids.Patch_Stance_Warmup_StanceTick:Postfix"] = 0x5C889CFD838613F3,            // Apex Mechanoids 1.7, DLL of 2026-11-22 04:58 (verb read without Traverse)
			["Verse.TickManager:TickManagerUpdate"] = 0xAB7DC7A9BC06CD13,
			["AlteredCarbon.Building_SleeveGestator:FinishGrowth"] = 0x5014B1C9DEAAE0F7,                  // Altered Carbon 2 1.6 DLL, 2026-12-09 (dependency reset before resurrect)
			["Verse.HediffComp_SeverityPerDay:SeverityChangePerDay"] = 0xF3B21070401B26C7,                // game 1.7.5028, 2026-12-09 (dependency paused in sleeve casket stasis)
			["RimWorld.PregnancyUtility:IsUsableBedFor"] = 0x9CE1760640CD55CB,                         // game 1.7.5014, 2026-11-20 (no birth in an Altered Carbon sleeve casket)
			["RimWorld.StunHandler:Notify_DamageApplied"] = 0xCC957D7E9068D0E4,                        // game 1.7.5014, 2026-11-20 ("Adapted" text once a second)
			["Verse.Pawn_HealthTracker:PostApplyDamage"] = 0x1EB57575F86E1722,                        // game 1.7.5014, 2026-11-21 (no zero-severity damage hediffs)
			["Verse.Sound.SubSustainer:StartSample"] = 0x67FC4FEDBDE80470,                             // game 1.7, 2026-11-24 (no sample on an ended sustainer)
			["RimWorld.QuestPart_SubquestGenerator_Gravcores:QuestPartTick"] = 0xBDA5F1C79124587B,     // game 1.7.5014, 2026-11-20 (cheap tests first)
			["RimWorld.QuestPart_SubquestGenerator_Gravcores:get_CanGenerateSubquest"] = 0x321033575562FEBA,
			["RimWorld.JobDriver_BoardOrLeaveGravship:GetGotoToil"] = 0x24058C036B304E93,               // game 1.7.5014, 2026-11-23 (stale leave/board ship job ends)
			["RimWorld.QuestGen.QuestGen_Get:GetMap"] = 0xFDB582358D368DA7,                             // game 1.7.5014, 2026-11-23 (Better Beggars: request on a stocked map)
			["BetterBeggars.QuestNode_Root_Beggars_WantThing_Vanilla:RunInt"] = 0x1471BE01935A9CDF,     // Better Beggars 1.7 DLL, 2026-11-23
			["BetterBeggars.QuestNode_Root_Beggars_WantThing_Vanilla:TestRunInt"] = 0x592895DAD3977993,
			["BetterBeggars.QuestNode_Root_Beggars_WantThing_Drugs:RunInt"] = 0x7D0E5489F47A7DD6,
			["BetterBeggars.QuestNode_Root_Beggars_WantThing_Drugs:TestRunInt"] = 0x55E5DD90B712052D,
			["Verse.CellInspectorDrawer:OnGUI"] = 0x9B6D3F3538CF77A4,                                  // game 1.7.5014, 2026-11-22 (wider Alt cell inspector)
			["Verse.CellInspectorDrawer:DrawRow"] = 0x9E6789CE72AFBBA3,
			["Verse.CellInspectorDrawer:DrawThingRow"] = 0x4C1BBE7F62A8C3E7,
			["Verse.CellInspectorDrawer:DrawHeader"] = 0xE05F2F2DA1B1EE90,
			["Verse.CellInspectorDrawer:DrawDivider"] = 0xB7AA389D2F58C9E9,
			["Verse.CellInspectorDrawer:DrawMapInspector"] = 0xAC885AEF50EFF98C,
			["Verse.CellInspectorDrawer:DrawWorldInspector"] = 0xB74C8C907324A8A7,
			["Verse.Widgets:GetIconFor"] = 0xCAAD517F39B2A76C,                                         // (Thing, ...) overload, game 1.7.5014, 2026-11-22 (VEF floor graphic icon scale)
			["TD_Enhancement_Pack.WorkGiver_HaulUrgentlyRefill:PotentialWorkThingsGlobal"] = 0x6B194DE993E18FAD, // TD Enhancement Pack - Continued 1.7, 2026-11-20
			["TD_Enhancement_Pack.WorkGiver_HaulUrgentlyRefill:NeedsRefill"] = 0x33D2C3F09D5FF6F2,          // TD Enhancement Pack - Continued 1.7, DLL of 2026-10-22 (urgent refill: cheap tests first)
			["TD_Enhancement_Pack.Alert_NoBill:GetReport"] = 0xCCD4217D374F59EC,
			["HospitalityCasino.JobDriver_PlaySlotMachine+<>c__DisplayClass1_0:<MakeNewToils>b__1"] = 0x0D6426E34E862B9B, // Hospitality: Casino 1.7, DLL of 2026-10-29 (slot players without a recreation need)
			["AncientMarketAI_Libraray.JobGier_EnterSubMap:TryGiveJob"] = 0x40F9C1A202E3AF3B,              // Ancient urban ruins, 1.6 DLL of 2025-12-11 (duty asked first)
			["SatelliteMinimap.Feed:GatherCore"] = 0x8DE81F8EF7D9D5CA,                             // Satellite Minimap 1.1.2, DLL of 2026-10-09 (Mechanoids layer row, marker cap)
			["SatelliteMinimap.Feed:Add"] = 0x7B585F47FD6B42DC,
			["VanillaGravshipExpanded.CompVariableEfficiencyBattery:get_Efficiency"] = 0x84CE9C7D35E2523F,  // Vanilla Gravship Expanded 1.7, DLL of 2026-12-04 (minified capacitor inspect)
			["VanillaGravshipExpanded.CompVariableEfficiencyBattery:PostSpawnSetup"] = 0x466DF75424799E51,  // Vanilla Gravship Expanded 1.7, DLL of 2026-12-04
			["VanillaTemperatureExpanded.Comps.CompResourceSingleton:CompInspectStringExtra"] = 0x546C150691849975,  // Vanilla Temperature Expanded 1.7, DLL of 2026-12-04 (minified AC control unit inspect)
			["VanillaTemperatureExpanded.Comps.CompCeilingFan:CompTick"] = 0xB2EEBFA2E3D8C2AE,               // Vanilla Temperature Expanded 1.7, DLL on disk 2026-12-11 (fan angle wraps at 360)
			["AlphaGenes.CompTargetEffect_XenotypeNullifier:DoEffectOn"] = 0xA000F9513A932821,                      // Alpha Genes 1.7, DLL on disk 2026-12-12 (nullifier keeps the germline xenotype)
			["ReinforcedMechanoids.FloatMenuOptionProvider_MachineEquip:GetSingleOptionFor"] = 0x9E063AA1ED5DAA63,      // Reinforced Mechanoid 2 (Continued) 1.7, DLL on disk 2026-12-12 (equip option on weapons only)
			["GestaltEngine.CompGestaltEngine:PostSpawnSetup"] = 0x6B4F72709CD034BE,                                  // Reinforced Mechanoid 2 (Continued) 1.7, DLL on disk 2026-12-12 (gestalt engine control groups)
			["GestaltEngine.CompGestaltEngine:SetLevel"] = 0x13977F0545D14684,
			["GestaltEngine.Pawn_MechanitorTracker_TotalBandwidth:Postfix"] = 0x0EC9EB0D9944A015,
			["GestaltEngine.Pawn_MechanitorTracker_TotalAvailableControlGroups:Postfix"] = 0xFCF962DDDF01E3FC,
			["RimWorld.WealthWatcher:ForceRecount"] = 0x3A763AD62ABD4019,                                             // game 1.7.5028, 2026-12-16 (recount must not abort map init)
			["UIRethemed.LoadingScreen.LoadingWindow:TitleBar"] = 0x07FF1120A8737E5D,                             // UI Rethemed - Loading Screen 1.7, DLL of 2026-12-08 (long status in the small font)
			["UIRethemed.InspectorTabs.GearTab:AddCompared"] = 0xC7B37E8A08A1E516,                              // UI Rethemed 1.7, DLL on disk 2026-12-12 (compare gear with the same wielder)
			["RimWorld.StatWorker_MeleeAverageDPS:GetCurrentWeaponUser"] = 0xFB6979A2FA58E18C,
			["SatelliteMinimap.Feed:AvgOf"] = 0xCD8F08D1138B12E9,                                 // Satellite Minimap 1.1.2, DLL of 2026-10-09 (texture colour cache limit)
			["SatelliteMinimap.MinimapWindow:OpenLayersMenu"] = 0xE47E83E43EE95A27,
			["SatelliteMinimap.MinimapWindow:Toggle"] = 0x2C37E6475E92163E,
			["SatelliteMinimap.MinimapSettings:ExposeData"] = 0x75F6660846866D5A,
			["RimWorld.Planet.SettleUtility:AddNewHome"] = 0x7310A23BD6F3D63E,                       // game 1.7.5014, 2026-11-22 ("live in a new settlement" want goes to the settlers)
			["WantsAndQuirks.SettleUtility_AddNewHome_Patch:Postfix"] = 0x74906C525BD832E1,          // Character Development, DLL of 2026-11-27
			["Impact.WeaponEqualizer:Run"] = 0xFC3B14BF7DB2BCE2,                                   // IMPACT - Combat Overhaul 1.0.1, 2026-11-23 (damage floor scaled by rate of fire)
			["Impact.WeaponEqualizer:Equalize"] = 0xEF0B66E9178B4A5A,
			["Impact.WeaponEqualizer:GetClamps"] = 0x55A423DD45A86ED9,
			["Impact.WeaponEqualizer:ShouldEqualize"] = 0xB7CD4110FA07356C,
			["RimWorld.PawnApparelGenerator:GenerateStartingApparelFor"] = 0x9C8F04172C53B448,       // game 1.7, 2026-11-30 (no gear for babies)
			["RimWorld.PawnInventoryGenerator:GenerateInventoryFor"] = 0xE43232C62D3E8092,
			["RimWorld.PawnWeaponGenerator:TryGenerateWeaponFor"] = 0xC34FAD94282362A8,
			["RimWorld.Planet.TileFinder:TryFindNewSiteTile"] = 0x760440373FE9F18C,
			["Inventory.ThinkNode_LoadoutRealisation:TryIssueJobPackage"] = 0xE4C9E40941AFFE99,          // Compositable Loadouts 1.7
			["Inventory.PawnColumnWorker_LoadoutState:DoHeader"] = 0x74F8831EB00E8782,                    // Compositable Loadouts 1.7, 2026-12-07 (themed Assign column)
			["Inventory.PawnColumnWorker_LoadoutState:DoCell"] = 0x905DE4A62E8266E3,
			["Inventory.PawnColumnWorker_LoadoutState:GetMinWidth"] = 0xE79752B60BF36980,
			["Inventory.PawnColumnWorker_LoadoutState:GetOptimalWidth"] = 0x8C6B746CAD2BC846,
			["Inventory.PawnColumnWorker_LoadoutState:GetMinHeaderHeight"] = 0x376A289BCBB28AC0,
			["Inventory.LoadoutCopyPaste:Draw"] = 0x544E4045EC6710B2,
			["SmartMedicine.Dialog_StockUp:WindowUpdate"] = 0x1A7C0CEE121963B3,                          // Smart Medicine - Continued 1.7, 2026-12-07 (Stock Up column)
			["UIRethemed.Plants.PlantHere:Cells"] = 0x16BDE2378485328E,                                   // () overload, UI Rethemed - Plants 1.7, DLL of 2026-12-13 (no light warning for cave plants that live in light)
			["UIRethemed.Assign.AssignColumns:Layout"] = 0x50321AC9C01FEC73,                              // UI Rethemed - Assign 1.7, DLL of 2026-12-07 15:21 (wider apparel policy column)
			["ColonyManagerRedux.Manager:FinalizeInit"] = 0x8B09360C156DCDBD,
			["ColonyManagerRedux.Managers.ManagerTab_Power:AddAutoCreatedJob"] = 0xEDD23D6F9184B968,     // Colony Manager Redux 0.27.0, DLL of 2026-12-20
			["ColonyManagerRedux.RimWorld_GravshipUtility_PreLaunchConfirmation:AddColonyManagerReduxLaunchConfirmationText"] = 0x84B03C093EDC853B,
			["BetterDistressCall.Varieties.SpecialLabyrinthMapComponent:IsValidTeleportCell"] = 0x798200773CE78D0E,
			["BetterDistressCall.Varieties.SpecialLabyrinthMapComponent:TeleportPawnsClosing"] = 0x2B8279C276E942CD,   // Better Distress Call 1.6 folder
			["VREHussars.Gene_Dutiful:RegisterMentalState"] = 0xD50D074490A1055B,                    // VRE Hussars 1.6 folder, DLL of 2025-11-12
			["VFEMedieval.JobDriver_TrainAtDummy:DrawEquipmentAiming"] = 0xE0C2E6C06FF5E9E9,         // VFE Medieval 2 1.6 folder, DLL of 2026-10-25 (training dummy weapon skin)
			["Hospitality.LordToil_VisitPoint:GetVisitScore"] = 0xD76F4A6FE4281972,                  // Hospitality 1.7, DLL of 2026-11-20 21:09 (visit score)
			["Hospitality.Utilities.GuestUtility:CheckForRogueGuests"] = 0x8D8469B39E41A7D7,           // Hospitality 1.7, DLL of 2026-11-20 21:09
			["VEF.Abilities.Ability:AICanUseOn"] = 0x0BA076CC4F903E82,                               // VEF 1.7 DLL of 2026-12-12
			["Fortified.MechModificationWindowUtility:CanOpenFor"] = 0xBB8F564AD15DDFFD,             // Fortified Features Framework 1.7, DLL of 2026-12-18
			["RimWorld.Skyfaller:SpawnThings"] = 0x73312D1A1EF370B1,                                // game 1.7, 2026-12-01 (shuttle lost on landing)
			["Verse.ThingOwner:DoTick"] = 0x66204AEE509F1FB5,                                          // game 1.7.5026, 2026-12-01 (boxed buildings stop ticking)
			["MutatorWorldIcons.WorldDrawLayer_MutatorWorldIcons:InitializeTileMaterialCache"] = 0xFE23051DC419C309, // MutatorWorldIcons DLL of 2025-12-22 (tile debug log)
			["VendingMachines.JobDriver_BuyItem:BuyThing"] = 0xC30FCE80622FAA1F,                       // Hospitality: Vending machines 1.7 DLL of 2026-10-29 (purchase message)
			["VEF.Weapons.VanillaExpandedFramework_Pawn_ApparelTracker_Notify_ApparelRemoved_Patch:Postfix"] = 0xA36E27F08AD91B1E, // VEF 1.7, 2026-12-02 (heavy weapon drop on unspawned pawn)
			["VanillaTraitsExpanded.WaitTickAction_Patch:Postfix"] = 0x37B4A233B704F781,                // Vanilla Traits Expanded 1.7 DLL, 2026-12-02 (snob art view after the job ended)
			["GravshipCrewManifestSaver.Patch_Dialog_BeginGravshipLaunch_Constructor:Postfix"] = 0x623F0E60E41AA291, // Gravship Crew Manifest Saver 1.4, 2026-12-02 (saved crew outside the launch candidate pool)
			["GravshipCrewManifestSaver.Patch_RitualBehaviorWorker_GravshipLaunch_TryExecuteOn:Postfix"] = 0xAA153C75F655BC0C, // same DLL (one manifest per ship)
			["VanillaGravshipExpanded.Dialog_BeginRitual_ShowRitualBeginWindow_Patch:ClearLaunchState"] = 0x4C317694A439C18D, // VGE 1.7 DLL, 2026-12-10 (launch order left over from before a load)
			["Verse.Game:LoadGame"] = 0x0457922B35FEA2A7,                                                // game 1.7, 2026-12-10 (same fix)
			["Verse.Game:InitNewGame"] = 0x33F5BEF679ACCE81,                                             // game 1.7, 2026-12-10 (same fix)
			["ComfortBunny.Bunny:Pose"] = 0x0B84A5A6E5158527,
			["YayoAnimation.HarmonyPatches.PawnPatches.HandsPatch:DrawLayer"] = 0xC3AD118EE27C6C7B,
			["RimWorld.Dialog_BeginPsychicRitual:.ctor"] = 0x0FDC7F992E590A84,                           // game 1.7.5028, 2026-12-04 (last invoker, chanters and defenders put back)
			["RimWorld.Dialog_BeginPsychicRitual:Start"] = 0x01B1076F3F84EC21,                           // game 1.7.5028, 2026-12-04
			["RimWorld.CompScanner:get_CanUseNow"] =0xAD7F8ABF23828203,                                 // game 1.7, 2026-12-01 (scanner "Nothing" option)
			["RimWorld.CompLongRangeMineralScanner:PostExposeData"] = 0x1B3DBB5572812A0C,                 // game 1.7, 2026-12-01
			["RimWorld.CompLongRangeMineralScanner:CompGetGizmosExtra"] = 0x38DFAF8B14931729,             // game 1.7, 2026-12-01 (iterator stub)
			["ShowMeYourHands.HandDrawer:averageColorFromTexture"] = 0x38ECDA10D7C98931,                 // Show Me Your Hands 1.7 DLL, 2026-12-02 (UI blink: render texture left active)
			["VSE.Passions.PassionPatches:LearnRateFactor_Prefix"] = 0xC610A54947A6B413,                  // Vanilla Skills Expanded 1.7, DLL of 2026-11-04 (per-tick stat reads)
			["RimWorld.CompScanner:Used"] = 0xE7B3DD613B597884,                                           // game 1.7, 2026-12-09 (per-tick stat reads)
			["RimWorld.CompBiosculpterPod:get_CleanlinessSpeedFactor"] = 0xED8C41A217556368,              // game 1.7, 2026-12-09
			["RimWorld.CompBiosculpterPod:GetCycleSpeedFactorForPawn"] = 0x6E787D13EBF5B092,              // game 1.7, 2026-12-09
			["RimWorld.WorkGiver_DoBill:StartOrResumeBillJob"] = 0x2F4034CD5E08332D,                      // game 1.7, 2026-12-09 (ingredient search cap per bench visit)
			["RimWorld.WorkGiver_DoBill:TryFindBestBillIngredients"] = 0x2F9022D995C99D18,                // game 1.7, 2026-12-09
			["ApexMechanoids.Building_RepairStation:CanAutoRepairCallPawn"] = 0x5CECFF9436D76FB5,         // Apex Mechanoids 1.7, DLL of 2026-11-22 04:58 (auto-repair search: cheap tests first)
			["ApexMechanoids.Building_RepairStation:CanAcceptPawn"] = 0x50F36BD9C38C78D2,                 // Apex Mechanoids 1.7, DLL of 2026-11-22 04:58
			["ApexMechanoids.Building_RepairStation:TryFindAutoRepairCandidate"] = 0x848F33D6D659460B,    // Apex Mechanoids 1.7, DLL of 2026-11-22 04:58
			["AlphaPrefabs.BlueprintUtils:get_ModActive"] = 0xC3CD31156D4B5E6D,                          // Alpha Prefabs 1.7, 2026-12-11 (Export button with Blueprints (Continued))
			["RimWorld.WorkGiver_ConstructDeliverResourcesToBlueprints:JobOnThing"] = 0x89D392C0934A73F0, // game 1.7, 2026-12-13 (old floor out before new terrain)
			["RimWorld.WorkGiver_ConstructDeliverResourcesToBlueprints:HasJobOnThing"] = 0x9E8CDDEDCEEFD2D3, // game 1.7, 2026-12-13
			["WorldMapLife.WMLLife:GravshipWay"] = 0xDAED7877ACD2BD9B, // World Map in Motion, 2026-12-13 (no trail for a hidden ship)
			["WorldMapLife.WMLLife:DrawFlight"] = 0x80DF0E002AD5D26C, // World Map in Motion, 2026-12-13 (trail at ship height)
			["VOEAdditionalOutposts.Outpost_Ranch:get_ResultOptions"] = 0xD0A40317C29261B5, // VOE Additional Outposts 1.6, 2026-12-13 (steady egg count)
			["RimWorld.Frame:CompleteConstruction"] = 0x7FB246B2394F879C,                                 // game 1.7, 2026-12-13
			["ForgetfulMechResurrection.GameComponent_ForgetfulMechResurrection:RemoveMech"] = 0x1BC47D955C5954FC, // Forgetful Mech Resurrection 1.7, DLL of 2026-10-20 (dead mechanitor)
			["raceQuestPawn.PawnGenerator_GeneratePawn:Prefix"] = 0xDA69CB1FC87E4F68,                    // Real Faction Guest 1.7, DLL of 2026-12-15 (faction branch has no humanlike filter)
			["MoreIncidents.MOIncidentWorker_PodCrashTribal:TryExecuteWorker"] = 0x101E888C846FEE75,     // Mo'Events 1.7, DLL of 2026-11-16 (tribal aid faction pick)
			["LivingBonds.JobGiver_FamilySkygaze:TryGiveJob"] = 0x2BD8F77FD7DB6CAB, // Living Bonds 1.7, DLL of 2026-12-06 (skygazing off schedule)
			["RimWorld.GravshipUtility:GenerateGravship"] = 0x4B8C92FE1A227438,                           // game 1.7, 2026-12-13 (crew check at takeoff)
			["Weathering.Host.WeatheringMod:Push"] = 0xED998F679E6CDEF0, // Weathering 1.7, DLL of 2026-12-19 (cleaning area choice)
			["Weathering.Host.SettingsWindow:Choice"] = 0x6A18E65D2F497F7A, // Weathering 1.7, DLL of 2026-12-19 (cleaning area choice)
			["Weathering.Upkeep.AutoRestore:Wanted"] = 0x5ACC35244F3678C7, // Weathering 1.7, DLL of 2026-12-19 (cleaning area choice)
			["Weathering.Upkeep.AutoRestore:WantedCell"] = 0xDF5AEF5D84687CD6, // Weathering 1.7, DLL of 2026-12-19 (cleaning area choice)
			["Weathering.Upkeep.AutoRestore:Step"] = 0xEB08A7EE94269F7B, // Weathering 1.7, DLL of 2026-12-19 (cleaning area choice)
			["Weathering.Upkeep.AutoRestore:StepCells"] = 0x28F27B1CD31AC324, // Weathering 1.7, DLL of 2026-12-19 (cleaning area choice)
			["CleaningAreaRelaunched.CleaningAreaRelaunched_Util:GetCleanArea"] = 0xD9B02D52DE61B82C, // Cleaning Area Relaunched 1.6, DLL of 2025-11-12 (cleaning area choice)
		};

		// "Namespace.Type:Method". Null and silent when the type (i.e. the mod) is absent. A missing method is an
		// error unless optional (a build that never had it). An unrecorded fingerprint is a warning with the value.
		// args picks one overload.
		// Harmony 3's string forms of AccessTools.Field and PropertyGetter throw NullReferenceException when the type is
		// missing (its mod is not loaded). One such call aborted the whole constructor. These return null instead.
		internal static FieldInfo FieldByName(string name)
		{
			int colon = name.IndexOf(':');
			return AccessTools.Field(AccessTools.TypeByName(name.Substring(0, colon)), name.Substring(colon + 1));
		}

		internal static MethodInfo GetterByName(string name)
		{
			int colon = name.IndexOf(':');
			return AccessTools.PropertyGetter(AccessTools.TypeByName(name.Substring(0, colon)), name.Substring(colon + 1));
		}

		internal static MethodInfo Target(string name, bool optional = false, Type[] args = null)
		{
			int colon = name.IndexOf(':');
			var type = AccessTools.TypeByName(name.Substring(0, colon));
			if (type == null)
			{
				// No type: its mod is not loaded (normal), or the mod is loaded and moved or removed the type. Only the
				// second is an error: a fix whose target type vanished never attaches, and nothing else would say so.
				if (!optional && TypeNamespace(name.Substring(0, colon)) is { } ns && LoadedNamespaces().Contains(ns))
					Log.Error($"[Harmony3StrictCompat] {name}: type no longer exists although its mod is loaded: its mod updated, remove or redo this fix");
				return null;
			}
			var method = AccessTools.DeclaredMethod(type, name.Substring(colon + 1), args);
			if (method == null)
			{
				if (!optional) Log.Error($"[Harmony3StrictCompat] {name} no longer exists: its mod updated, remove or redo this fix");
				return null;
			}
			Fingerprint(name, method);
			return method;
		}

		static HashSet<string> loadedNamespaces;

		static string TypeNamespace(string typeName)
		{
			var outer = typeName.Split('+')[0];
			int dot = outer.LastIndexOf('.');
			return dot > 0 ? outer.Substring(0, dot) : null;
		}

		// Built once, on the first missing type (every inactive mod's fix gets there).
		static HashSet<string> LoadedNamespaces()
		{
			if (loadedNamespaces != null) return loadedNamespaces;
			loadedNamespaces = new HashSet<string>();
			foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
			{
				Type[] types;
				try { types = asm.GetTypes(); }
				catch (ReflectionTypeLoadException e) { types = e.Types; }
				catch { continue; }
				foreach (var t in types)
					if (t?.Namespace != null) loadedNamespaces.Add(t.Namespace);
			}
			return loadedNamespaces;
		}

		internal static bool tmmGuildSkipped;
		internal static MethodInfo doBillJobOnThing;
		static bool SkipOriginal() => false;

		// Each name is checked once: a later Target() of the same method may run after compat itself patched it,
		// and the IL read back from a patched method differs (seen with UIR Core HoverCard.Region, 2026-11-25).
		static readonly HashSet<string> fingerprinted = new();

		internal static void Fingerprint(string name, MethodBase method)
		{
			if (!fingerprinted.Add(name)) return;
			if (method == null)
			{
				Log.Error($"[Harmony3StrictCompat] {name} no longer exists: its mod updated, remove or redo this fix");
				return;
			}
			ulong hash = IlHash(method);
			if (!Fingerprints.TryGetValue(name, out var expected))
				Log.Warning($"[Harmony3StrictCompat] {name} has no recorded fingerprint; add 0x{hash:X16}");
			else if (hash != expected)
				Log.Error($"[Harmony3StrictCompat] {name} changed (IL 0x{hash:X16}, recorded 0x{expected:X16}): its mod updated, check whether this fix is still needed");
		}

		static ulong IlHash(MethodBase method)
		{
			var il = method.GetMethodBody()?.GetILAsByteArray();
			if (il == null) return 0;
			ulong hash = 14695981039346656037;
			foreach (var b in il) hash = (hash ^ b) * 1099511628211;
			return hash;
		}

		// ---- MVCF per-verb weapon stats ----------------------------------------------------------------
		// MVCF (shipped inside VEF) gives a weapon with 2+ verbs per-verb base accuracy and cooldown: its
		// VerbProperties.GetStatValue returns the verb's accuracyTouch..Long / defaultCooldownTime, and its
		// AdjustedAccuracy / AdjustedCooldown transpilers force that as the stat's base value in combat. Most such
		// weapons (every VWE Coilguns gun, for one) never set those verb fields, so the defaults win: 100% base
		// accuracy at every range and a 1 s cooldown instead of the gun's statBases. Treat a verb field still at its
		// VerbProperties default as unset, so MVCF falls back to the weapon's own stat. A verb that sets its own value
		// keeps it (only a verb deliberately set to exactly 1.0 accuracy / 0 cooldown is lost, which nothing does).
		internal static bool VerbStatUnset(VerbProperties verb, StatDef stat) =>
			stat == StatDefOf.RangedWeapon_Cooldown ? verb.defaultCooldownTime == 0f
			: stat == StatDefOf.AccuracyTouch ? verb.accuracyTouch == 1f
			: stat == StatDefOf.AccuracyShort ? verb.accuracyShort == 1f
			: stat == StatDefOf.AccuracyMedium ? verb.accuracyMedium == 1f
			: stat == StatDefOf.AccuracyLong && verb.accuracyLong == 1f;

		static void MvcfUnsetVerbStat(VerbProperties __0, StatDef __1, ref float? __result)
		{
			if (__result.HasValue && __0 != null && VerbStatUnset(__0, __1)) __result = null;
		}

		// MVCF's info card then lists accuracy/cooldown once more per weapon, computed from the bare def (no
		// quality, no traits), right next to vanilla's real per-thing rows. Drop its row when no verb overrides it.
		static void MvcfHideUnsetStatRow(List<VerbProperties> __0, StatDef __1, ref StatDrawEntry __result)
		{
			if (__result != null && __0 != null && __0.All(v => VerbStatUnset(v, __1))) __result = null;
		}

		// MVCF's Range row averages verb.burstShotCount instead of verb.range (so a 1-shot gun reads "Range 1").
		// Rebuild it like vanilla: verb range x RangedWeapon_RangeMultiplier, one value per distinct verb range.
		// ponytail: no weather range cap (vanilla clamps the row in fog/smoke); add it if the card must match exactly.
		static IEnumerable<StatDrawEntry> MvcfFixRange(IEnumerable<StatDrawEntry> entries, List<VerbProperties> __0,
			StatCategoryDef __1, StatRequest __2)
		{
			string label = ((string)"Range".Translate()).CapitalizeFirst();
			foreach (var entry in entries)
				yield return entry.LabelCap == label ? RangeEntry(__0, __1, __2) ?? entry : entry;
		}

		static StatDrawEntry RangeEntry(List<VerbProperties> verbs, StatCategoryDef category, StatRequest req)
		{
			var ranged = verbs?.Where(v => v != null && v.Ranged).ToList();
			if (ranged == null || ranged.Count == 0) return null;
			float mult = req.HasThing ? req.Thing.GetStatValue(StatDefOf.RangedWeapon_RangeMultiplier) : 1f;
			var sb = new StringBuilder("Stat_Thing_Weapon_Range_Desc".Translate());
			sb.AppendLine().AppendLine();
			foreach (var v in ranged)
				sb.AppendLine($"{(v.label ?? v.verbClass?.Name).CapitalizeFirst()}: {v.range * mult:F0}");
			if (!Mathf.Approximately(mult, 1f))
				sb.AppendLine().AppendLine("Stat_Thing_Weapon_Range_Multiplier".Translate() + ": x" + mult.ToStringPercent());
			string value = string.Join(" / ", ranged.Select(v => (v.range * mult).ToString("F0")).Distinct());
			return new StatDrawEntry(category, "Range".Translate(), value, sb.ToString(), 5390);
		}

		// ---- Smarter Visitors + Hospitality --------------------------------------------------------------
		// Smarter Visitors prefixes Trigger_TicksPassed.ActivateOn for every ticks trigger of a VisitColony lord, not
		// only Hospitality's stay timer (Trigger_TicksPassedAndOkayToLeave): also vanilla's Trigger_TicksPassedWithoutHarm
		// (1200) that returns the group from LordToil_DefendPoint to its travel toil after a fight. With "Visitors will
		// not leave if needing medical rest" on, one hurt visitor pushes that deadline out by 2500 ticks every time it
		// comes up, so a group hurt while leaving stands at its defend point eating and sleeping and never exits.
		// Its prefix handles the stay timer only; every other ticks trigger runs vanilla.
		// The same prefix also holds a group whose "afraid to leave" question waits as a letter (VisitorQuestionLetter):
		// the stay timer reports "not yet" until the letter is answered, dismissed or timed out. svAskingLord names the
		// group while Smarter Visitors' prefix runs, so the leave question it opens can be turned into that letter.
		internal static Type svStayTimer;
		internal static Lord svAskingLord;

		static bool SvOnlyStayTimer(Trigger_TicksPassed __0, Lord __1, ref bool __3, ref bool __result)
		{
			if (!svStayTimer.IsInstanceOfType(__0))
			{
				__result = true; // run Trigger_TicksPassed.ActivateOn unchanged
				return false;
			}
			if (VisitorQuestionLetter.Holds(__1))
			{
				__3 = false;     // the stay timer has not run out
				__result = false; // skip Smarter Visitors' prefix and the original
				return false;
			}
			svAskingLord = __1;
			return true;
		}

		static void SvAskDone() => svAskingLord = null;

		// ---- Needs check before the world exists ---------------------------------------------------------
		// Game.LoadGame scribes the quest manager before the world. A pawn deep-saved inside a QuestPart (e.g. the two
		// VGE_Astropede in a ShipChunk_Mech quest) is constructed then; Pawn_NeedsTracker's ctor runs
		// AddOrRemoveNeedsAsAppropriate, whose MechEnergy branch reads Faction.OfPlayer -> Find.FactionManager ->
		// Find.World.factionManager with Find.World still null ("Error while determining if X should have Need
		// MechEnergy"). The ctor's result is thrown away anyway: ExposeData loads the saved needs list right after.
		// Give no needs until a world (or the world being generated) exists; every later call sees one.
		static bool NoNeedsBeforeWorld(ref bool __result)
		{
			if (Current.Game?.World != null || Current.CreatingWorld != null) return true;
			__result = false;
			return false;
		}

		// ---- Factions left without a leader -----------------------------------------------------------------
		// RimPacts' government in exile takes a fallen faction's leader in. When the exile leaves (15 days without a
		// restoration) or is dismissed, DismissExilePawn discards the pawn but never tells its faction, so the
		// faction keeps a discarded leader, saved as null: vanilla FactionTick then logs "Faction leader for X is
		// null" (Iremar). RimPacts 2026-11-07 added its own daily RptLeaderRepair, but it skips defeated factions, so
		// a fallen faction whose exiled leader was discarded still ends up leaderless. Vanilla picks a successor
		// whenever a leader dies or leaves; do the same, silently: right after RimPacts discards a leader, and
		// after every load for any faction that should have one but doesn't.
		static bool NeedsLeader(Faction f) =>
			!f.IsPlayer && !f.Hidden && !f.temporary && f.def.humanlikeFaction && (f.leader == null || f.leader.Discarded);

		static void RepairMissingLeaders()
		{
			foreach (var f in Find.FactionManager.AllFactionsListForReading)
				if (NeedsLeader(f) && f.TryGenerateNewLeader())
					Log.Message($"[Harmony3StrictCompat] {f.Name} had no leader, new leader {f.leader.LabelShort}");
		}

		static void RpReplaceDismissedLeader(Pawn p)
		{
			if (p == null) return;
			foreach (var f in Find.FactionManager.AllFactionsListForReading)
				if (f.leader == p && f.TryGenerateNewLeader())
					Log.Message($"[Harmony3StrictCompat] RimPacts discarded exiled leader {p.LabelShort}; {f.Name}'s new leader is {f.leader.LabelShort}");
		}

		// ---- RimPacts: trader weather tolerance for the pack animals only ---------------------------------------
		// "Protect ordinary traders from temperature" (wardTraderTemp) gives every caravan member Rpt_TradeTempWard
		// (comfy temperature -1000/+1000 for 5 days). It only gated the vanilla trader-arrival and new-lord hooks;
		// RimPacts' own caravans (treaty trade, called and grand caravans, their escorts) call WardLordPawns directly.
		// Personal rule: people dress for the weather (Dress for the Weather), so the ward is for animals only, and only
		// while the setting is on. WardLordPawns is replaced by that rule, and a ward on anyone else drops on the
		// hediff's next 250-tick check.
		static MethodInfo rpSettingsGetter;
		static FieldInfo rpWardTraderTemp;

		static bool RpWardEnabled() => rpSettingsGetter.Invoke(null, null) is not { } settings || (bool)rpWardTraderTemp.GetValue(settings);

		static bool RpWardAllowed(Pawn pawn) => pawn.RaceProps.Animal && RpWardEnabled();

		static bool RpWardOnlyWhenEnabled(Lord l)
		{
			if (l?.ownedPawns == null || !RpWardEnabled()) return false;
			var ward = DefDatabase<HediffDef>.GetNamed("Rpt_TradeTempWard");
			foreach (var pawn in l.ownedPawns)
				if (pawn != null && !pawn.Dead && pawn.health?.hediffSet != null && pawn.RaceProps.Animal && !pawn.health.hediffSet.HasHediff(ward))
					pawn.health.AddHediff(ward);
			return false;
		}

		static void RpWardDropWhenDisabled(HediffComp __instance)
		{
			var pawn = __instance.Pawn;
			if (pawn == null || !pawn.IsHashIntervalTick(250) || RpWardAllowed(pawn) || !pawn.health.hediffSet.hediffs.Contains(__instance.parent)) return;
			pawn.health.RemoveHediff(__instance.parent);
		}

		// ---- Better Scroll Bars: GUI backend wrapper bypassed by the ImGui host ---------------
		// Better Scroll Bars wraps GuiBackend.Current from an OnGUI on the Camera object. The 1.7 ImGui host swaps its
		// own backend in for every GUI pass (ImGuiHost.Activation: Current = host.guiBackend) and restores the previous
		// one afterwards, so the wrapper never saw the frame: stock grey scroll bars. After the host's swap the same
		// wrapper goes around the host backend, built once per host backend. Readable Numbers had the same problem
		// until its 2026-11-19 update, which prefixes ImGuiGuiBackend.DrawText/MeasureText itself.
		static Type guiWrapBsb;
		static UnityStubs.Gui.IGuiBackend guiWrapBase, guiWrapped;

		static void GuiHostKeepModBackends()
		{
			var current = UnityStubs.Gui.GuiBackend.Current;
			if (current == null || current == guiWrapped || guiWrapBsb.IsInstanceOfType(current)) return;
			if (current != guiWrapBase)
			{
				// ponytail: one cached chain; rebuilt whenever a different host backend is activated
				guiWrapBase = current;
				guiWrapped = (UnityStubs.Gui.IGuiBackend)Activator.CreateInstance(guiWrapBsb, current);
			}
			UnityStubs.Gui.GuiBackend.Current = guiWrapped;
		}

		// ---- RimPacts + Dress for the Weather: caravan guards spawned in batches ---------------------------------
		// RimPacts' own trade caravans (TrySpawnTradeCaravanRobust) skip the vanilla guard generation and spawn the
		// guards one per step later (CaravanGuardStep: GeneratePawn, GenSpawn.Spawn, lord.AddPawn). Dress for the
		// Weather only dresses pawns from IncidentWorker_NeutralGroup.SpawnPawns, so these guards arrived in whatever
		// their kind generated. Under Alpha Memes' "naked truth" (AM_Armour_Forbidden destroys all generated apparel)
		// that was nothing at -75 C, while the trader, who goes through SpawnPawns, got dressed. Each guard a step adds
		// to its lord now gets Dress for the Weather's treatment too.
		static Action<Pawn, Map> dftwDressCall;
		static Action dftwPairsCall;
		static bool rpGuardStepping;
		static Lord rpGuardPairsLord;

		static void RpGuardStepBegin() => rpGuardStepping = true;

		static Exception RpGuardStepEnd(Exception __exception)
		{
			rpGuardStepping = false;
			return __exception;
		}

		static void RpGuardDressForWeather(Lord __instance, Pawn p)
		{
			if (!rpGuardStepping || p?.apparel == null || !p.Spawned) return;
			try
			{
				// ponytail: apparel pairs rebuilt once per caravan lord, not per guard (same list DftW builds per incident)
				if (rpGuardPairsLord != __instance)
				{
					dftwPairsCall();
					rpGuardPairsLord = __instance;
				}
				dftwDressCall(p, p.Map);
			}
			catch (Exception e)
			{
				Log.ErrorOnce($"[Harmony3StrictCompat] Dress for the Weather on RimPacts caravan guard {p}: {e}", 0x5D7A61);
			}
		}

		// ---- RimPacts auto-resolved defense: wounds land weeks late ---------------------------------------
		// WorldComponentTick runs DefAutoTick (every 250 ticks) only while a defend mission exists. The mission ends
		// when the auto-defense is settled, but fighters who flew out get their "minor wounds" (bruises added directly,
		// no damage event) on the first DefAutoTick after they are back: that never comes, the record stays, and the
		// bruises (and the result letter) appear out of nowhere when the next defense plea arrives, seen 30 days later
		// on 2026-11-16. Run DefAutoTick on the same 250-tick beat while records are left and no mission is active.
		// Only when every record is settled: an unsettled one still needs its mission.
		static MethodInfo rpDefAutoTick, rpDefendMission;
		static FieldInfo rpDefAutoRecs, rpDefAutoSettled;

		static void RpAutoDefenseFinishes(object __instance)
		{
			int ticks = Find.TickManager.TicksGame;
			if (ticks % 250 != 0 || rpDefendMission.Invoke(__instance, null) != null) return;
			if (rpDefAutoRecs.GetValue(__instance) is not System.Collections.ICollection { Count: > 0 } recs) return;
			foreach (var rec in recs)
				if (rec == null || !(bool)rpDefAutoSettled.GetValue(rec)) return;
			rpDefAutoTick.Invoke(__instance, [ticks]);
		}

		// ---- RimPacts: no revolt back to a faction that is being absorbed -----------------------------------
		// AbsorbFaction sends "Faction absorbed" at once but moves every settlement after the first over the following
		// days (absorbPlans), and the loser is only marked defeated once the last one has moved. TryRevertConquered
		// (conquered settlements returning to their original owner) skips only defeated owners, so in that window a
		// settlement already handed over could revolt back: on 2026-11-17 "Invaders" returned to the absorbed Slayers,
		// who then outlive their own absorption. Skip the revolt while the original owner still has absorb plans.
		static MethodInfo rpOriginalOwnerOf;
		static FieldInfo rpAbsorbPlans, rpPlanLoser;

		static bool RpNoRevoltToAbsorbed(object __instance, Settlement s, ref string __result)
		{
			if (rpOriginalOwnerOf.Invoke(__instance, [s]) is not Faction owner || rpAbsorbPlans.GetValue(__instance) is not IList plans) return true;
			foreach (var plan in plans)
				if (rpPlanLoser.GetValue(plan) == owner)
				{
					__result = "original owner is being absorbed (Harmony3StrictCompat)";
					return false;
				}
			return true;
		}

		// ---- RimPacts trade protection pact: only route settlements count --------------------------------
		// The pact covers "settlements your trade routes depend on", and RimPacts only offers the defense battle
		// for a settlement one of the player's trade routes ends at (IsProtectedByTradePact). ApplyProtectionFailure
		// has no such check: any settlement of the pact faction falling tears up the pact and the trade agreement
		// (trust -25, "A promise unkept") without the player ever being asked to defend it. Skip the penalty for
		// settlements that were never protected.
		static MethodInfo rpIsProtected;

		static bool RpProtectionOnlyRoutes(object __instance, Settlement s) =>
			(bool)rpIsProtected.Invoke(__instance, new object[] { s });

		// ---- Trade ship pawns duplicated into world pawns ------------------------------------------------
		// Seen 2026-11-01, three times in one session: a slave for sale aboard an orbital trade ship is also in
		// WorldPawns (mothballed). Both are deep-saved, so every load creates two objects with the same thingID
		// ("Exception registering ... already been added" for the pawn, its gear, hediffs, genes, MVCF verbs).
		// The ship's copy is the one trade uses; cross-refs resolved to whichever loaded first. Source mod unknown
		// yet: this drops the world copy after load and logs the ship, so the pattern stays visible.
		static void DropWorldCopiesOfShipPawns()
		{
			var world = Find.WorldPawns;
			foreach (var map in Find.Maps)
				foreach (var ship in map.passingShipManager.passingShips)
				{
					if (ship is not TradeShip trader) continue;
					foreach (var pawn in trader.Goods.OfType<Pawn>().ToList())
					{
						var worldCopy = world.AllPawnsAliveOrDead.FirstOrDefault(p => p != pawn && p.thingIDNumber == pawn.thingIDNumber);
						if (worldCopy == null) continue;
						world.RemovePawn(worldCopy);
						Log.Warning($"[Harmony3StrictCompat] {pawn.LabelShort} ({pawn.ThingID}) was both aboard {trader.name} and a world pawn; dropped the world copy");
					}
				}
		}

		// ---- Triumphant Research: empty carousel --------------------------------------------------------
		// Its FinishProject prefix opens Window_ResearchComplete whenever project.UnlockedDefs is non-empty, but the
		// window's ctor keeps only unlock groups whose every prerequisite is finished. A thing that several mods'
		// recipes make under different research (MSS Fun and Tweaks' neutroamine recipe, 2026-11-01) lands in a group
		// with unfinished prerequisites, so the list ends up empty and DrawBottom indexes unlockedDefs[0]: red
		// error every frame and a blank window. Fall back to the unfiltered list the opener already checked.
		static void TrFillEmptyCarousel(ResearchProjectDef __0, List<Def> ___unlockedDefs)
		{
			if (___unlockedDefs.Count == 0 && __0?.UnlockedDefs != null)
				___unlockedDefs.AddRange(__0.UnlockedDefs);
		}

		// ---- Sensible Bed Ownership reservation prefix ---------------------------------------------------
		// SBO's ReservationManager.Reserve prefix reads target.Thing.Map.reservationManager without a null
		// check; a bed that was just despawned (e.g. replaced via Replace Stuff) has no map, so it throws and
		// the pawn's tick errors out. For an unspawned bed, skip SBO's prefix and let vanilla Reserve decide.
		// __1 is SBO's "target" parameter; __result is SBO's own return value (true = run vanilla Reserve).
		// ---- Vanilla: a click on a plant grower selects the grower first ---------------------------------------------
		// Personal tweak: Selector.SelectUnderMouse sorts what is under the mouse by this key (0 first) and a repeat
		// click on the same spot moves to the next entry. Vanilla gives 0 only to storage, so a click on a plant pot or a
		// hydroponics basin picked the plant. Plant growers (any Building_PlantGrower subclass) get 0 too: first click the
		// grower, second the plant.
		static void PlantGrowerSelectedFirst(object x, ref int __result)
		{
			if (x is Building_PlantGrower) __result = 0;
		}

		// ---- Vanilla (+ GUI Performance Patch + VEF abilities): tooltips on the top row of small gizmos ----
		// DrawGizmoGrid records how high the grid reaches (HeightDrawnRecently) but for shrunk commands it stores
		// Mathf.Min(heightDrawn, row top), so small-button rows stacked above the big ones are left out (and the
		// height even drops to the small row's bottom). WOWGAG's GUI Performance Patch reuses the previous frame's
		// gizmo objects while the mouse is outside that height; VEF's Command_Ability prepends its label to
		// defaultDesc on every shrunk draw, so a reused object's tooltip text grew each frame, TooltipHandler saw a
		// new tip every frame and its delay never ran out: no tooltips on the top small row. Store Mathf.Max instead.
		static IEnumerable<CodeInstruction> GizmoHeightCoversShrunkRows(IEnumerable<CodeInstruction> instructions)
		{
			var codes = instructions.ToList();
			var min = AccessTools.Method(typeof(Mathf), nameof(Mathf.Min), [typeof(float), typeof(float)]);
			var max = AccessTools.Method(typeof(Mathf), nameof(Mathf.Max), [typeof(float), typeof(float)]);
			var height = AccessTools.Field(typeof(GizmoGridDrawer), "heightDrawn");
			var hits = new List<int>();
			for (int i = 0; i + 1 < codes.Count; i++)
				if (codes[i].Calls(min) && codes[i + 1].StoresField(height))
					hits.Add(i);
			if (hits.Count != 1 || height == null)
			{
				Log.Error($"[Harmony3StrictCompat] GizmoGridDrawer.DrawGizmoGrid shrunk-row height not found ({hits.Count} matches): the game updated, redo this fix");
				return codes;
			}
			codes[hits[0]].operand = max;
			return codes;
		}

		// ---- TD Enhancement Pack: deterioration alert without corpses ---------------------------------------------
		// Personal tweak: the "Deteriorating" alert already leaves out rotting corpses, but lists every fresh one left
		// outside (raid dead), burying real items in the list. Drop all corpses from it.
		static void TdDeteriorationNoCorpses(ref IEnumerable<Thing> __result)
		{
			if (__result != null) __result = __result.Where(t => t is not Corpse);
		}

		// ---- Smart Medicine: "use nearby medicine" measured in tiles ---------------------------------------------
		// Find swaps inventory medicine (doctor's, patient's) for equal ground medicine when the ground one's distance
		// <= minDistance + distanceToUseEqualOnGround * 2. minDistance is the doctor-patient Manhattan distance in
		// tiles, but the ground distance is the pathfinding cost (walking ticks, ~10-13 a tile) from the medicine to
		// the doctor plus from the medicine to the patient, so the "6 spaces" setting meant about one tile and a
		// cabinet 4 tiles from the bed never qualified. Swap that one read for the Manhattan detour in tiles; the
		// sort and the time-until-death limit keep Smart Medicine's own path cost.
		static FieldInfo smEvalDistance, smEvalThing, smNearbySetting;
		[ThreadStatic] static Pawn smFindHealer, smFindPatient;

		static void SmFindRemember(Pawn healer, Pawn patient)
		{
			smFindHealer = healer;
			smFindPatient = patient;
		}

		static int SmGroundTiles(Thing medicine)
		{
			if (medicine == null || smFindHealer == null || smFindPatient == null) return int.MaxValue;
			return (medicine.Position - smFindHealer.Position).LengthManhattan + (medicine.Position - smFindPatient.Position).LengthManhattan;
		}

		static IEnumerable<CodeInstruction> SmNearbyInTiles(IEnumerable<CodeInstruction> instructions)
		{
			var codes = instructions.ToList();
			var hits = new List<int>();
			for (int i = 0; i < codes.Count; i++)
				if (codes[i].LoadsField(smEvalDistance) && codes.Skip(i + 1).Take(5).Any(c => c.LoadsField(smNearbySetting)))
					hits.Add(i);
			if (hits.Count != 1)
			{
				Log.Error($"[Harmony3StrictCompat] Smart Medicine nearby-medicine check not found ({hits.Count} matches): its mod updated, redo this fix");
				return codes;
			}
			codes[hits[0]].operand = smEvalThing;
			codes.Insert(hits[0] + 1, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Harmony3StrictCompatMod), nameof(SmGroundTiles))));
			return codes;
		}

		// ---- Common Sense: no sweep before medical bed rest ------------------------------------------------------
		// Its "clean before working" StartJob prefix queues a Clean job (filth in the target's room) ahead of any job
		// with allowOpportunisticPrefix aimed at a building, vanilla LayDown on a bed included. It only skips pawns
		// that need a tend right now, so a tended flu patient on bed rest gets up to sweep each time it lies down
		// again, and a doctor's tend fails meanwhile (GoodLayingStatusForTend needs the patient in bed). Cleaning
		// before ordinary sleep stays. __0 = the job about to start, __1 = the pawn.
		static bool CsNoSweepBeforeMedicalRest(Job __0, Pawn __1, ref Job __result)
		{
			if (__0?.def != JobDefOf.LayDown || __1?.health == null || !HealthAIUtility.ShouldSeekMedicalRest(__1)) return true;
			__result = null;
			return false;
		}

		// Ritual Size Attenuation keeps quality data per lord ritual and reads its comp from the ritual's precept
		// (ritual.Ritual.outcomeEffect), or from the bestowing ceremony's outcome. VFE Empire's art exhibit, grand
		// ball and parade are LordJob_Ritual without a precept (Ritual null) and not bestowings, so the participant
		// count / quality postfixes throw a NullReferenceException inside the outcome's Apply. For the art exhibit
		// that aborts StopExhibit after exhibitFinished is set but before the "CeremonyFinished" memo, and the lord
		// stays in the show toil forever (guests and colonists kept awake, starving). Such a data ref has no comp
		// (its constructor already logged "Failed to find the ritual quality comp"), so answer null: every caller
		// of GetFor then skips it and the ritual uses its unattenuated quality.
		static AccessTools.FieldRef<object, Lord> raLord;
		static AccessTools.FieldRef<object, int> raCompIndex;

		static bool RaCompWithoutPrecept(object __instance, ref RitualOutcomeComp_Quality __result)
		{
			var ritual = raLord(__instance)?.LordJob as LordJob_Ritual;
			if (raCompIndex(__instance) >= 0 && (ritual is LordJob_BestowingCeremony || ritual?.Ritual != null)) return true;
			__result = null;
			return false;
		}

		static bool SboUnspawnedBedPrefix(LocalTargetInfo __1, ref bool __result)
		{
			if (__1.HasThing && __1.Thing is Building_Bed && __1.Thing.Map == null)
			{
				__result = true;
				return false;
			}
			return true;
		}

		// ---- Harmony 3 __instance type validation -------------------------------------------------------
		// Harmony 3 rejects a patch whose __instance parameter type doesn't match the patched class, aborting
		// the owning mod's whole PatchAll. These patches never dereference __instance beyond a base class both
		// types share, so Harmony 3's own uncheckedReferenceBinding restores the 1.6 behaviour safely.
		// key: "<assembly>|<declaring type name>|<method name>"
		static readonly HashSet<string> Unchecked = new()
		{
		};

		static string Key(MethodInfo m) => $"{m.Module.Assembly.GetName().Name}|{m.DeclaringType?.Name}|{m.Name}";

		// ---- Patches aimed at an inherited method go to the declaring type ----------------------------------
		// Harmony 3 refuses a MethodInfo taken from a subclass that does not override the method ("You can only
		// patch implemented methods/constructors. Patch the declared method ... instead"); Harmony 2 patched the
		// declaring type's method. TD Enhancement Pack's PatchFluffy asks for ManagerTab_X:PreOpen on a fixed list
		// of Colony Manager tabs; Colony Manager Redux 0.26.0 (2026-12-17) has tabs on that list without their own
		// PreOpen (Power, Production, Trading, Overview), so the static constructor threw. A type whose static
		// constructor failed throws again on every later use, and PatchFluffy's prefixes were already attached to
		// the Foraging, Forestry, Hunting, Mining, Livestock and Import/Export tabs. Hand Harmony the declared
		// method, as Harmony 2 did. Only requests that would otherwise throw are changed.
		// The hook is on PatchProcessor.Patch, not on the two-line constructor, which the JIT may inline.
		static readonly AccessTools.FieldRef<PatchProcessor, MethodBase> processorOriginal =
			AccessTools.FieldRefAccess<PatchProcessor, MethodBase>("original");
		static readonly AccessTools.FieldRef<PatchProcessor, Harmony> processorInstance =
			AccessTools.FieldRefAccess<PatchProcessor, Harmony>("instance");
		static void PatchDeclaredMethod(PatchProcessor __instance)
		{
			var original = processorOriginal(__instance);
			if (original is null || original.IsDeclaredMember()) return;
			var declared = original.GetDeclaredMember();
			if (declared is null || declared == original) return;
			Log.Message($"[Harmony3StrictCompat] {processorInstance(__instance)?.Id}: patch of inherited {original.ReflectedType?.Name}.{original.Name} goes to {declared.DeclaringType?.FullName}.{declared.Name}");
			processorOriginal(__instance) = declared;
		}

		static void PatchCtorPrefix(HarmonyMethod method)
		{
			if (method?.method is null) return;
			var key = Key(method.method);
			if (Unchecked.Contains(key))
			{
				method.uncheckedReferenceBinding = true;
				Log.Message($"[Harmony3StrictCompat] unchecked binding for {key}");
			}
		}

		// ---- Too Many Mods xpath case -------------------------------------------------------------------
		// TMM (wara.toomanymods, last updated 2026-05) writes "Defs/thingDef[" in 22 xpaths, all aimed at
		// Rimsenal: Murder diversified items. XPath is case-sensitive, so they match nothing; required ones fail
		// with red errors. No def element is named "thingDef", so correcting the case only makes such a patch do
		// what its author meant.
		const string BrokenXpathPrefix = "Defs/thingDef[", FixedXpathPrefix = "Defs/ThingDef[";
		static int xpathFixCount;
		static readonly AccessTools.FieldRef<PatchOperationPathed, string> xpathRef =
			AccessTools.FieldRefAccess<PatchOperationPathed, string>("xpath");
		static void FixXpathPrefix(PatchOperation __instance)
		{
			if (__instance is not PatchOperationPathed pathed) return;
			ref var xpath = ref xpathRef(pathed);
			if (xpath == null) return;
			var trimmed = xpath.TrimStart('/', ' ', '\t', '\r', '\n');
			if (!trimmed.StartsWith(BrokenXpathPrefix, StringComparison.Ordinal)) return;
			xpath = FixedXpathPrefix + trimmed.Substring(BrokenXpathPrefix.Length);
			if (++xpathFixCount <= 3 || xpathFixCount % 10 == 0)
				Log.Message($"[Harmony3StrictCompat] fixed xpath case ({xpathFixCount}): {xpath}");
		}

		// ---- Conditional patches skipped entirely (reported as succeeded) --------------------------------
	//  - Rimsenal Faction Pack - Spacer (3086137468) adds CompProperties_Styleable to the mech commander helmet,
	//    Dresser, EndTable and FloodLight whenever the def has a <comps> node, without checking for an existing style
	//    comp. 1.7's ApparelBase already supplies one for the helmet, and every styling mod (VIE Memes, Alpha Memes,
	//    Sophian Style, Medieval 2, Dune) guards its own furniture add. Two comps save sourcePrecept/styleDef twice
	//    ("Tried to register the same load ID twice" on every load; 7 EndTable + 6 Dresser, 2026-10-29; an Alpha
	//    Memes Mesoamerican flood light, 2026-11-05).
	//    Key: conditional xpath -> substring the patch's sourceFile must contain. The other mods' guarded adds use
	//    the very same inner xpath, so the file check is what keeps them alive (v20 emptied them all: no comp,
	//    styles lost).
	static readonly Dictionary<string, string> SkippedConditionals = new()
	{
		["/Defs/ThingDef[defName = \"Apparel_ArmorHelmetMechCommander\"]/comps"] = "3086137468",
		["/Defs/ThingDef[defName = \"Dresser\"]/comps"] = "3086137468",
		["/Defs/ThingDef[defName = \"EndTable\"]/comps"] = "3086137468",
		["/Defs/ThingDef[defName = \"FloodLight\"]/comps"] = "3086137468",
	};
	// The operation still runs normally (never skip Apply itself: XML Extensions tracks every Apply with a
		// prefix/finalizer pair, and an early return desyncs its error stack so it then reports every optional
		// patch failure). Emptying both branches makes it a no-op; the mod's <success>Always</success> keeps it quiet.
		static readonly AccessTools.FieldRef<PatchOperationConditional, PatchOperation> matchRef =
			AccessTools.FieldRefAccess<PatchOperationConditional, PatchOperation>("match");
		static readonly AccessTools.FieldRef<PatchOperationConditional, PatchOperation> nomatchRef =
			AccessTools.FieldRefAccess<PatchOperationConditional, PatchOperation>("nomatch");
		static void SkipConditionalPrefix(PatchOperation __instance)
		{
			if (__instance is not PatchOperationConditional cond) return;
			var xpath = xpathRef(cond);
			if (xpath == null || !SkippedConditionals.TryGetValue(xpath.Trim(), out var fileMarker)) return;
			if (cond.sourceFile == null || !cond.sourceFile.Contains(fileMarker)) return;
			if (matchRef(cond) == null && nomatchRef(cond) == null) return;
			matchRef(cond) = null;
			nomatchRef(cond) = null;
			Log.Message($"[Harmony3StrictCompat] emptied duplicate-comp patch: {xpath.Trim()} ({cond.sourceFile})");
		}

		// ---- Required patches whose target another mod removes on purpose (reported as succeeded) -----------
		//  - Vanilla Pawns Retextured (2275310562) replaces the renderNodeProperties of the Eyes_Red and Eyes_Gray
		//    genes. Genetic Biotech for Facial Animation (3501317537, update of 2026-11-26 06:50) removes those nodes
		//    so Facial Animation's own eyes take the colour, and it loads earlier, so VPR's replaces find nothing:
		//    four red errors on every start from 2026-11-26. Loaded the other way round, Genetic Biotech would remove
		//    VPR's nodes anyway, so the replace has nothing to give.
		//  - Rimsenal Factions (Continued) (3530301107) adds faction weapon tags to GD_BSLauncher and
		//    GD_INGrenadeLauncher. Rimsenal core (update of 2026-12-17 07:02) replaced both, and GD_SKGrenadeLauncher,
		//    with the player-crafted GD_MultiRifle, which carries no weapon tags and generateAllowChance 0, so
		//    there is nothing to tag: two red errors on every start. The Greydale pawn kinds keep their other
		//    tags. (The same dead defs in Too Many Mods' base stockpile lists are removed by LocalTweaks.)
		//    Key: xpath -> substring the patch's sourceFile must contain.
		// The op still runs (a present node is still replaced); only its result counts as success, which also
		// clears the error XML Extensions queued for it and keeps PatchOperation.Complete quiet. If the mod
		// changes the xpath, the key stops matching and the red error comes back.
		static readonly Dictionary<string, string> ObsoleteOps = new()
		{
			["/Defs/GeneDef[defName=\"Eyes_Red\"]/renderNodeProperties"] = "2275310562",
			["/Defs/GeneDef[defName=\"Eyes_Gray\"]/renderNodeProperties"] = "2275310562",
			["Defs/ThingDef[defName=\"GD_BSLauncher\"]/weaponTags"] = "3530301107",
			["Defs/ThingDef[defName=\"GD_INGrenadeLauncher\"]/weaponTags"] = "3530301107",
		};
		static readonly FieldInfo successField = AccessTools.Field(typeof(PatchOperation), "success");
		static readonly object successAlways = Enum.Parse(successField.FieldType, "Always");
		static void ObsoleteOpPrefix(PatchOperation __instance)
		{
			if (__instance is not PatchOperationPathed pathed || xpathRef(pathed) is not { } xpath) return;
			if (!ObsoleteOps.TryGetValue(xpath.Trim(), out var fileMarker) || pathed.sourceFile?.Contains(fileMarker) != true) return;
			if (successField.GetValue(pathed).Equals(successAlways)) return;
			successField.SetValue(pathed, successAlways);
			Log.Message($"[Harmony3StrictCompat] obsolete patch counted as succeeded: {xpath.Trim()} ({pathed.sourceFile})");
		}
	}

	// ---- MVCF per-verb stats: startup report ----------------------------------------------------------------
	// Lists the weapons the MvcfUnsetVerbStat fallback changes (2+ verbs, some ranged verb leaves accuracy or
	// cooldown at its default), so the fix is visibly active and its reach is known.
	[StaticConstructorOnStartup]
	static class ReportMvcfVerbStats
	{
		static readonly StatDef[] Stats = [StatDefOf.RangedWeapon_Cooldown, StatDefOf.AccuracyTouch,
			StatDefOf.AccuracyShort, StatDefOf.AccuracyMedium, StatDefOf.AccuracyLong];

		static ReportMvcfVerbStats()
		{
			if (AccessTools.TypeByName("MVCF.Utilities.VerbStatsUtility") == null) return;
			var names = DefDatabase<ThingDef>.AllDefs
				.Where(d => d.IsWeapon && d.Verbs != null && d.Verbs.Count > 1
					&& d.Verbs.Any(v => v.Ranged && Stats.Any(s => Harmony3StrictCompatMod.VerbStatUnset(v, s))))
				.Select(d => d.defName).ToList();
			if (names.Count > 0)
				Log.Message($"[Harmony3StrictCompat] MVCF multi-verb weapons now using their own accuracy/cooldown: {names.Count} ({string.Join(", ", names.Take(12))}{(names.Count > 12 ? ", ..." : "")})");
		}
	}

	// ---- VEF verb range factor without shared-state mutation ---------------------------------------------
	// VEF scales ranged verbs by the pawn's VEF_VerbRangeFactor with a Prefix on VerbProperties.AdjustedRange that
	// multiplies the def-shared verbProps.range field in place and a Finalizer that restores it. Two overlapping
	// calls (1.7 runs more off the main thread) leave the field stuck at the multiplied value: a unique gauss
	// revolver's low-power verb sat at 29.85 (19.9 x 1.5) on 2026-10-31, for every copy of that def, until restart.
	// Replace the pair with a postfix that scales the return value; same number, nothing shared written.
	// Runs after loading: VEF patches in its Mod constructor, which comes later in load order than this mod.
	[StaticConstructorOnStartup]
	static class VefRangeFactor
	{
		static StatDef rangeFactor;

		static VefRangeFactor()
		{
			LongEventHandler.ExecuteWhenFinished(Apply);
		}

		static void Apply()
		{
			const string cls = "VEF.Weapons.VerbUtility+VerbProperties_AdjustedRange_Patch";
			var prefix = Harmony3StrictCompatMod.Target(cls + ":Prefix");
			var finalizer = Harmony3StrictCompatMod.Target(cls + ":Finalizer");
			rangeFactor = DefDatabase<StatDef>.GetNamedSilentFail("VEF_VerbRangeFactor");
			if (prefix == null || finalizer == null || rangeFactor == null) return;
			var original = AccessTools.Method(typeof(VerbProperties), nameof(VerbProperties.AdjustedRange));
			var harmony = new Harmony("sammael.harmony3strictcompat");
			harmony.Unpatch(original, prefix);
			harmony.Unpatch(original, finalizer);
			harmony.Patch(original, postfix: new HarmonyMethod(typeof(VefRangeFactor), nameof(ScaleResult)));
			Log.Message("[Harmony3StrictCompat] VEF verb range factor now applied to the result instead of the shared verb def");
		}

		// Mirrors VEF: only ranged verbs, only pawn attackers; the weather cap vanilla applied still bounds it unless
		// the weapon is a unique one that ignores accuracy maluses (the same exemption vanilla uses for the cap).
		static void ScaleResult(VerbProperties __instance, Verb ownerVerb, Thing attacker, ref float __result)
		{
			if (!__instance.Ranged || attacker is not Pawn pawn) return;
			float factor;
			try { factor = pawn.GetStatValue(rangeFactor, true, 60); }
			catch { return; }
			if (Mathf.Approximately(factor, 1f)) return;
			__result *= factor;
			if (ownerVerb?.EquipmentSource != null && ownerVerb.EquipmentSource.TryGetComp<CompUniqueWeapon>(out var unique) && unique.IgnoreAccuracyMaluses) return;
			var map = attacker.MapHeld;
			if (map != null && map.weatherManager.CurWeatherMaxRangeCap >= 0f)
				__result = Mathf.Min(__result, map.weatherManager.CurWeatherMaxRangeCap);
		}
	}

	// ---- Duplicate biome wild plants ----------------------------------------------------------------------
	// ReGrowth 2 and its plant patches can list the same plant twice in a biome's wildPlants. 1.7's
	// BiomeDef.CachePlantCommonalitiesIfShould does Dictionary.Add per record, so the duplicate throws during
	// world generation and aborts the whole Landmarks and Mutators steps. Keep the first record of each plant.
	[StaticConstructorOnStartup]
	static class DedupeBiomeWildPlants
	{
		static readonly AccessTools.FieldRef<BiomeDef, List<BiomePlantRecord>> wildPlantsRef =
			AccessTools.FieldRefAccess<BiomeDef, List<BiomePlantRecord>>("wildPlants");

		static DedupeBiomeWildPlants()
		{
			foreach (var biome in DefDatabase<BiomeDef>.AllDefs)
			{
				var list = wildPlantsRef(biome);
				if (list == null) continue;
				var seen = new HashSet<ThingDef>();
				int removed = list.RemoveAll(r => r?.plant != null && !seen.Add(r.plant));
				if (removed == 0) continue;
				// Drop anything cached from the broken list; the getters rebuild it.
				AccessTools.Field(typeof(BiomeDef), "cachedPlantCommonalities").SetValue(biome, null);
				AccessTools.Field(typeof(BiomeDef), "cachedWildPlants").SetValue(biome, null);
				Log.Message($"[Harmony3StrictCompat] {biome.defName}: removed {removed} duplicate wild plant record(s)");
			}
		}
	}

	// ---- Biosculpter Pod and Neural Supercharger Resize + Vanilla Textures Expanded: pod icon at its new size ----
	// The resizer swaps the pod's size and graphic and sets uiIcon to the new south texture from a callback queued in
	// its Mod constructor, which runs before the defs' own icon loading. VTE patches a uiIconPath (the full 3x2 menu
	// art) onto BiosculpterPod, so that later load put the wide icon back, and blueprints and the architect button drew
	// it squeezed into the new 1x2 proportions. Static constructors run after both: set the icon the resizer meant.
	// Only when the resizer's own graphic is in use (its texPath), so the standard size keeps VTE's icon.
	[StaticConstructorOnStartup]
	static class ResizedBiosculpterIcon
	{
		static ResizedBiosculpterIcon()
		{
			var pod = DefDatabase<ThingDef>.GetNamedSilentFail("BiosculpterPod");
			if (pod?.graphicData?.texPath == null || !pod.graphicData.texPath.StartsWith("BiosculpterPod/BiosculpterPod_") || pod.graphic == null)
				return;
			pod.uiIcon = (Texture2D)pod.graphic.MatSouth.mainTexture;
		}
	}

	// ---- Neural supercharger recharge bar below a one-tile-tall machine -------------------------------------------
	// CompRechargeable.CompTick puts the recharge progress bar mote 0.5 below the building's centre, which is on the
	// machine for the vanilla 1x3 supercharger. The resizer's 1x2 (or 1x1) supercharger turned east or west is only one
	// tile tall on screen, so the bar sat on its bottom edge, half outside. When the rotated footprint is one tile tall,
	// raise the bar to 0.3 below centre, inside the machine. Taller footprints keep vanilla's spot.
	static class RechargeBarInside
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("RimWorld.CompRechargeable:CompTick") is { } tick)
				harmony.Patch(tick, postfix: new HarmonyMethod(typeof(RechargeBarInside), nameof(Raise)));
		}

		static void Raise(CompRechargeable __instance, Effecter ___progressBar)
		{
			if (___progressBar?.children is { Count: > 0 } children && children[0] is SubEffecter_ProgressBar { mote: { } mote }
				&& __instance.parent.RotatedSize.z == 1)
				mote.offsetZ = -0.3f;
		}
	}

	// ---- Vanilla: long progress bars vanish after a game day --------------------------------------------------------
	// Mote_ProgressBar has solidTime 999 s, so the mote destroys itself 59,940 ticks after it spawns. SubEffecter_ProgressBar
	// only makes a mote while its field is null, and the field still holds the destroyed one, so the bar never comes back
	// until the effecter is cleaned up. A biosculpter cycle runs for days: pawns more than a day into a cycle had no bar
	// while newer ones did (2026-12-03). A save load showed the bars again because effecters are not saved. Prefix clears
	// a destroyed mote, so the next tick makes a new one.
	static class ProgressBarMoteRespawn
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("Verse.SubEffecter_ProgressBar:SubEffectTick") is { } tick)
				harmony.Patch(tick, prefix: new HarmonyMethod(typeof(ProgressBarMoteRespawn), nameof(DropDestroyed)));
		}

		static void DropDestroyed(SubEffecter_ProgressBar __instance)
		{
			if (__instance.mote is { Destroyed: true })
				__instance.mote = null;
		}
	}

	// ---- Vanilla + AutoExtractGenes: deathresting pawns pulled out of their casket -----------------------------------
	// AutoExtractGenes skips deathresting colonists when it picks a pawn, but a pick made before the deathrest stays on
	// the extractor. A deathresting pawn counts as downed, so vanilla WorkGiver_CarryToBuilding then carries the selected
	// pawn into the extractor and the deathrest is interrupted. Building_GeneExtractor.CanAcceptPawn, which the carry work
	// giver, the selection menu and AutoExtractGenes all ask, now refuses a deathresting pawn. AutoExtractGenes also
	// drops a pick that is deathresting, so the extractor goes on to another pawn and takes this one after its deathrest.
	static class GeneExtractorSkipsDeathrest
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("RimWorld.Building_GeneExtractor:CanAcceptPawn") is { } accept)
				harmony.Patch(accept, postfix: new HarmonyMethod(typeof(GeneExtractorSkipsDeathrest), nameof(RefuseDeathresting)));
			if (Harmony3StrictCompatMod.Target("AutoExtractGenes.AutoExtractGenesAssignerComp:checkForInsertions") is { } check)
				harmony.Patch(check, prefix: new HarmonyMethod(typeof(GeneExtractorSkipsDeathrest), nameof(DropDeathrestingPick)));
		}

		static void RefuseDeathresting(Pawn pawn, ref AcceptanceReport __result)
		{
			if (__result.Accepted && pawn.Deathresting)
				__result = "CommandDisabledDeathresting".Translate(pawn);
		}

		static void DropDeathrestingPick(ThingComp __instance)
		{
			if (__instance.parent is Building_GeneExtractor { SelectedPawn.Deathresting: true } extractor && extractor.innerContainer.Count == 0)
				extractor.SelectedPawn = null;
		}
	}

	// ---- Show Me Your Hands: one frame of interface lost per newly seen glove ---------------------------------------
	// HandDrawer.averageColorFromTexture blits the apparel texture into a temporary render texture and only then saves
	// RenderTexture.active "to restore it". Graphics.Blit has already made the temporary one active, so the method
	// leaves its own released texture active. It runs from the map draw (hand colour from a pawn's gloves, once per
	// apparel item, also through Yayo Animation's hands layer), after FrameStart cleared the active texture, and the
	// 1.7 GUI backend then draws that frame's whole interface into the texture: the UI blinks once for each pawn with
	// hand apparel that first comes into view after a load. No error is logged. Found 2026-12-02 with a probe that
	// named who left a texture active at the start of the GUI pass. Restored afterwards.
	static class SmyhKeepActiveTexture
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("ShowMeYourHands.HandDrawer:averageColorFromTexture") is { } average)
				harmony.Patch(average, prefix: new HarmonyMethod(typeof(SmyhKeepActiveTexture), nameof(Keep)),
					finalizer: new HarmonyMethod(typeof(SmyhKeepActiveTexture), nameof(Restore)));
		}

		static void Keep(out RenderTexture __state) => __state = RenderTexture.active;
		static void Restore(RenderTexture __state) => RenderTexture.active = __state;
	}

	// ---- VQE The Generator: "Craft an ARC component" only sees the first thing in the target cell ------------------
	// CompAbilityCraftAnARCComponent.Apply takes target.Cell.GetThingList(map).FirstOrFallback() and refuses unless
	// that one thing is an advanced component. A component lying on a shelf or in any storage building, or sharing
	// its cell with filth or a hidden conduit, comes after that thing in the list, so the cast ended with "needs to
	// target an advanced component" (seen 2026-11-24 with Seaborgue). Look for the advanced component in the cell
	// instead; with none there the original refusal still happens.
	static class VqeArcComponentFindsComponent
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("VanillaQuestsExpandedTheGenerator.CompAbilityCraftAnARCComponent:Apply") is { } apply)
				harmony.Patch(apply, transpiler: new HarmonyMethod(typeof(VqeArcComponentFindsComponent), nameof(UseComponent)));
		}

		static IEnumerable<CodeInstruction> UseComponent(IEnumerable<CodeInstruction> instructions)
		{
			var codes = instructions.ToList();
			var first = codes.Where(c => c.opcode == OpCodes.Call && c.operand is MethodInfo m && m.Name == "FirstOrFallback").ToList();
			if (first.Count != 1)
			{
				Log.Error($"[Harmony3StrictCompat] VQE CompAbilityCraftAnARCComponent.Apply changed ({first.Count} FirstOrFallback calls): ARC component cast left as it is");
				return codes;
			}
			first[0].operand = AccessTools.Method(typeof(VqeArcComponentFindsComponent), nameof(ComponentOrFirst));
			return codes;
		}

		// Same stack shape as GenCollection.FirstOrFallback<Thing>(IEnumerable<Thing>, Thing).
		static Thing ComponentOrFirst(IEnumerable<Thing> things, Thing fallback) =>
			things.FirstOrDefault(t => t.def == ThingDefOf.ComponentSpacer) ?? things.FirstOrFallback(fallback);
	}

	// ---- VQE The Generator: efficiency / fuel rod calibration ends on its first tick after the first one ------------
	// Building_GenetronWithCalibration.Tick counts calibrationTimer up while in calibration mode and ends the
	// calibration (+1% output) once it passes 60000, but nothing ever sets it back to 0. From the second press on the
	// timer starts above 60000, so the low-power day is skipped and the bonus lands on the next tick (Chemfuel-fortified
	// ARC on 2026-11-26: calibrationCounter 5, calibrationTimer 60005). Building_GenetronWithFuelRodCalibration has the
	// same bug with fuelRodCalibrationTimer (shutdown day skipped, fuel x0.9 at once). On each start, clear a timer left
	// over from a finished calibration; the progress of one ended early by running out of fuel or a breakdown is kept,
	// as the mod does now.
	static class VqeArcCalibrationTimerReset
	{
		internal static void Init(Harmony harmony)
		{
			Harmony3StrictCompatMod.Target("VanillaQuestsExpandedTheGenerator.Building_GenetronWithCalibration:Tick");
			Harmony3StrictCompatMod.Target("VanillaQuestsExpandedTheGenerator.Building_GenetronWithFuelRodCalibration:Tick");
			if (Harmony3StrictCompatMod.Target("VanillaQuestsExpandedTheGenerator.Building_GenetronWithCalibration:Signal_CalibrationStarted") is { } eff)
				harmony.Patch(eff, prefix: new HarmonyMethod(typeof(VqeArcCalibrationTimerReset), nameof(ResetEfficiency)));
			if (Harmony3StrictCompatMod.Target("VanillaQuestsExpandedTheGenerator.Building_GenetronWithFuelRodCalibration:Signal_FuelRodCalibrationStarted") is { } rods)
				harmony.Patch(rods, prefix: new HarmonyMethod(typeof(VqeArcCalibrationTimerReset), nameof(ResetFuelRods)));
		}

		// 60000 = the mod's calibrationTime; a timer past it belongs to a calibration that completed.
		static void ResetEfficiency(ref int ___calibrationTimer)
		{
			if (___calibrationTimer > 60000) ___calibrationTimer = 0;
		}

		static void ResetFuelRods(ref int ___fuelRodCalibrationTimer)
		{
			if (___fuelRodCalibrationTimer > 60000) ___fuelRodCalibrationTimer = 0;
		}
	}

	// ---- VQE The Generator: overdrive cooldown is lost on every load -----------------------------------------------
	// Building_GenetronOverdrive.ExposeData scribes the field overdrive twice, the second time under the label
	// "overdriveCanBeReUsed"; the field overdriveCanBeReUsed itself is never saved and comes back as true (its
	// initializer) after every load. The "ARC overdrive" gizmo is then clickable during an overdrive or its 30-day
	// cooldown, the cooldown timer (saved, but only counted while the flag is false) stands still, and a load on
	// cooldown allows a new overdrive at once (seen 2026-12-05 on an Isotopic ARC). The flag is false exactly while
	// an overdrive runs or the cooldown timer has started (Signal_OverdriveOffCooldown sets both back), so rebuild
	// it from those two saved fields after loading; no extra save data.
	static class VqeArcOverdriveCooldownLoad
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("VanillaQuestsExpandedTheGenerator.Building_GenetronOverdrive:ExposeData") is { } expose)
				harmony.Patch(expose, postfix: new HarmonyMethod(typeof(VqeArcOverdriveCooldownLoad), nameof(RestoreFlag)));
		}

		static void RestoreFlag(bool ___overdrive, int ___overdriveCanBeReUsedTimer, ref bool ___overdriveCanBeReUsed)
		{
			if (Scribe.mode == LoadSaveMode.LoadingVars && (___overdrive || ___overdriveCanBeReUsedTimer > 0))
				___overdriveCanBeReUsed = false;
		}
	}

	// ---- Vanilla Quests Expanded - The Generator: overlay list refilled on a second spawn ------------------------------
	// Building_Genetron.SpawnSetup queues StoreGraphics, which Adds every overlay graphic to the building's own
	// cachedGraphics dictionary and never clears it. A gravship landing spawns the same building object a second time
	// in one session, the first Add meets its own key and throws "An item with the same key has already been added"
	// as a red "Could not execute post-long-event action", once per genetron on the ship at every landing (seen
	// 2026-12-06). The list was already complete, so nothing was lost; empty it before the refill.
	static class VqeGenetronGraphicsRefill
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("VanillaQuestsExpandedTheGenerator.Building_Genetron:StoreGraphics") is { } store)
				harmony.Patch(store, prefix: new HarmonyMethod(typeof(VqeGenetronGraphicsRefill), nameof(ClearFirst)));
		}

		static void ClearFirst(Dictionary<Graphic_Single, Tuple<bool, Vector2>> ___cachedGraphics) => ___cachedGraphics?.Clear();
	}

	// ---- Vanilla Gravship Expanded: astrofuel synthesizer breaks the gravship launch ----------------------------------
	// CompResourceTrader_AstrofuelSynthesizer.Notify_LinkRemoved starts with PipeNet.producersDirty = true. When the
	// synthesizer itself despawns, its pipe comp (earlier in the comp list) has already left the net and PipeNet is
	// null, so the unlink from CompAffectedByFacilities.PostDeSpawn throws. In a gravship launch that exception leaves
	// GravshipUtility.GenerateGravship half way: Gravship Fleet lifts the rest ("launch of ... threw while generating
	// the gravship"), but the source map keeps a full copy of the hull's substructure, floors, roofs and Build roof
	// area, and the synthesizer's cells keep a dead edifice entry (dark rectangle until a reload). Seen 2026-12-06 on
	// both launches of a ship with a synthesizer linked to an astropurifier. Without a net there is nothing to mark
	// dirty: do the rest of the method and skip the original.
	static class VgeSynthesizerUnlinkWithoutNet
	{
		static MethodInfo pipeNet, setBaseConsumption;
		static FieldInfo astropurifier, consumptionPerTick;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("VanillaGravshipExpanded.CompResourceTrader_AstrofuelSynthesizer:Notify_LinkRemoved") is not { } removed) return;
			var type = removed.DeclaringType;
			pipeNet = AccessTools.PropertyGetter(type, "PipeNet");
			setBaseConsumption = AccessTools.PropertySetter(type, "BaseConsumption");
			astropurifier = AccessTools.Field(type, "astropurifier");
			consumptionPerTick = AccessTools.Field(AccessTools.TypeByName("PipeSystem.CompProperties_ResourceTrader"), "consumptionPerTick");
			if (pipeNet == null || setBaseConsumption == null || astropurifier == null || consumptionPerTick == null)
			{
				Log.Error("[Harmony3StrictCompat] astrofuel synthesizer: PipeNet, BaseConsumption, astropurifier or consumptionPerTick no longer exists: its mod updated, remove or redo this fix");
				return;
			}
			harmony.Patch(removed, prefix: new HarmonyMethod(typeof(VgeSynthesizerUnlinkWithoutNet), nameof(UnlinkWithoutNet)));
		}

		static bool UnlinkWithoutNet(ThingComp __instance, object __0)
		{
			if (pipeNet.Invoke(__instance, null) != null) return true;
			if (astropurifier.GetValue(__instance) == __0)
			{
				astropurifier.SetValue(__instance, null);
				setBaseConsumption.Invoke(__instance, [consumptionPerTick.GetValue(__instance.props)]);
			}
			return false;
		}
	}

	// ---- Vanilla Odyssey: a launched gravship leaves its areas behind ------------------------------------------------
	// Gravship.CopyAreas copies the hull's cells of every area into the ship, and GravshipUtility.GenerateGravship then
	// clears only Build roof and No roof on the map it leaves. Home, snow/sand clear, pollution clear and every allowed
	// area keep the ship's footprint. Vanilla seldom shows it (the map is usually abandoned), but with a kept map the
	// ship lands back on it, CopyAreasIntoMap adds the footprint at the new spot to the area of the same label, and the
	// old footprint stays: seen 2026-12-07 with Cleaning Area Relaunched (its clean area is an Area_Allowed), the
	// ship's cleaning zone stayed where it took off and overlapped after a landing a few cells off. The ship carries
	// its areas, so take its cells out of every area of the old map once they are copied.
	// Auto home area also leaves a halo: AutoHomeAreaMaker marks Home 4 cells around every player building that spawns,
	// so each landing (and each building put up on the parked ship) grows Home past the hull, and that ring stayed
	// after launch (seen 2026-12-10: pawns ran into the forest to fight fires on two old landing spots). With auto
	// home on, also clear Home within 4 cells of the hull, except cells that a building or zone staying on the map
	// would mark itself. The ship's things are still spawned here (GenerateGravship despawns them after the ctor).
	static class GravshipTakesItsAreas
	{
		const int HomeBorder = 4; // AutoHomeAreaMaker.BorderWidth

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("RimWorld.Planet.Gravship:CopyAreas") is { } copy)
				harmony.Patch(copy, postfix: new HarmonyMethod(typeof(GravshipTakesItsAreas), nameof(ClearOldMap)));
			if (moveableLabel != null && Harmony3StrictCompatMod.Target("RimWorld.GravshipPlacementUtility:CopyAreasIntoMap") is { } land)
				harmony.Patch(land, prefix: new HarmonyMethod(typeof(GravshipTakesItsAreas), nameof(RestoreCarried)));
		}

		// Prisoner Realism's Prison Commons and Prison Work are areas of their own class. CopyAreas only knows Home,
		// allowed areas, snow clear and pollution clear, so what was painted on the ship's prison stayed on the old map
		// (and the clear below removed it): the ship arrived with an unpainted prison (2026-12-14). Carry them: the
		// hull's cells ride in the ship's allowed-area list under a marker label, which the ship saves with the rest
		// if the game is saved mid-flight, and are painted into the same area class on the map the ship lands on.
		// Without this mod at landing, vanilla makes an allowed area named after the marker from such an entry.
		const string CarryMarker = "H3SC-carry:";
		static readonly string[] carriedAreaTypes = { "PrisonerRealism.Area_PrisonCommons", "PrisonerRealism.Area_PrisonWork" };
		static readonly FieldInfo moveableLabel = AccessTools.Field(typeof(MoveableArea), "label");

		static void CarryModAreas(Gravship ship, Map map, IntVec3 origin, HashSet<IntVec3> hull)
		{
			if (moveableLabel == null)
				return;
			foreach (var area in map.areaManager.AllAreas)
			{
				string type = area.GetType().FullName;
				if (!carriedAreaTypes.Contains(type))
					continue;
				MoveableArea_Allowed carried = null;
				foreach (var cell in hull)
					if (area[cell])
						(carried ??= new MoveableArea_Allowed(ship, area)).Add(cell - origin);
				if (carried == null)
					continue;
				moveableLabel.SetValue(carried, CarryMarker + type);
				ship.areas.allowedAreas.Add(carried);
			}
		}

		static void RestoreCarried(Gravship __0, Map __1, IntVec3 __2)
		{
			var list = __0.areas.allowedAreas;
			for (int i = list.Count - 1; i >= 0; i--)
			{
				if (moveableLabel.GetValue(list[i]) is not string label || !label.StartsWith(CarryMarker))
					continue;
				var carried = list[i];
				list.RemoveAt(i);
				var type = AccessTools.TypeByName(label.Substring(CarryMarker.Length));
				if (type == null)
					continue; // its mod was removed mid-flight
				var areas = __1.areaManager.AllAreas;
				var area = areas.FirstOrDefault(a => a.GetType() == type);
				if (area == null)
					areas.Add(area = (Area)Activator.CreateInstance(type, __1.areaManager)); // as PrisonAreaTools.GetArea does
				foreach (var relative in carried.RelativeCells)
					if ((__2 + relative).InBounds(__1))
						area[__2 + relative] = true;
			}
		}

		static readonly FieldInfo shipThings = AccessTools.Field(typeof(Gravship), "things");

		static void ClearOldMap(Gravship __instance, Map __0, IntVec3 __1, HashSet<IntVec3> __2)
		{
			CarryModAreas(__instance, __0, __1, __2);
			foreach (var area in __0.areaManager.AllAreas)
				foreach (var cell in __2)
					area[cell] = false;
			if (Find.PlaySettings.autoHomeArea && __2.Count > 0)
			{
				var things = shipThings?.GetValue(__instance) as IDictionary;
				ClearHomeHalo(__0, __2, things?.Keys.OfType<Building>().ToHashSet() ?? new HashSet<Building>());
			}
		}

		// Rect AutoHomeAreaMaker.MarkHomeAroundThing marks.
		static CellRect HomeRect(Building b)
		{
			var size = b.RotatedSize;
			return new CellRect(b.Position.x - size.x / 2 - HomeBorder, b.Position.z - size.z / 2 - HomeBorder, size.x + 2 * HomeBorder, size.z + 2 * HomeBorder);
		}

		// The ship also takes buildings that stand off the substructure: wall attachments on its outer walls (the
		// attachment's cell is outside the wall; CopyCellContents adds them through GetAttachedBuildings) and engine
		// facilities. Read from the hull cells alone they look like staying buildings, and their rects were kept: seen
		// 2026-12-10 as ten blobs (348 cells) around 10 VGE wall firefoam poppers after a launch from a kept quest map.
		// So the ship's own thing list decides what leaves, and each leaving building's rect joins the halo.
		static void ClearHomeHalo(Map map, HashSet<IntVec3> hull, HashSet<Building> leaving)
		{
			var home = map.areaManager.Home;
			var halo = new HashSet<IntVec3>();
			foreach (var cell in hull)
				foreach (var c in CellRect.CenteredOn(cell, HomeBorder).ClipInsideMap(map))
					if (home[c] && !hull.Contains(c))
						halo.Add(c);
			foreach (var b in leaving)
				if (b.def.building?.expandHomeArea == true)
					foreach (var c in HomeRect(b).ClipInsideMap(map))
						if (home[c] && !hull.Contains(c))
							halo.Add(c);
			if (halo.Count == 0)
				return;

			// Same rects AutoHomeAreaMaker marks, for everything that stays: buildings not on the ship and zone cells.
			var reach = CellRect.FromCellList(halo).ExpandedBy(HomeBorder + 1);
			foreach (var b in map.listerBuildings.allBuildingsColonist)
			{
				if (!b.def.building.expandHomeArea || leaving.Contains(b) || !reach.Overlaps(b.OccupiedRect()))
					continue;
				foreach (var c in HomeRect(b))
					halo.Remove(c);
			}
			foreach (var zone in map.zoneManager.AllZones)
				foreach (var cell in zone.Cells)
					if (reach.Contains(cell) && !hull.Contains(cell))
						foreach (var c in CellRect.CenteredOn(cell, HomeBorder))
							halo.Remove(c);

			foreach (var c in halo)
				home[c] = false;
		}
	}

	// ---- Gravship launch dialog: outcome text squeezed into a one-line scroll box ------------------------------------
	// Dialog_BeginLordJob.DrawQualityFactors gives the outcome text (Dialog_BeginLordJob.DrawQualityDescription, plus
	// VGE's heat, fuel, gravdata and boon lines) only what is left of the right column under the quality factors. VGE
	// adds a fixed 100 px to the window; Better Gravship Launch's extra rows and a big ship's twelve factors take more,
	// and the text sat in a scroll box about one line high (seen 2026-12-10). After each draw, grow the window by what
	// the text overflowed, up to the screen height, keeping it centred. The next frame then fits the text.
	static class GravshipLaunchDialogFitsText
	{
		static FieldInfo descHeight;

		internal static void Init(Harmony harmony)
		{
			descHeight = AccessTools.Field(typeof(Dialog_BeginLordJob), "qualityDescHeight");
			if (descHeight != null && Harmony3StrictCompatMod.Target("RimWorld.Dialog_BeginLordJob:DrawQualityDescription") is { } draw)
				harmony.Patch(draw, postfix: new HarmonyMethod(typeof(GravshipLaunchDialogFitsText), nameof(Grow)));
		}

		static void Grow(Dialog_BeginLordJob __instance, Rect __0)
		{
			if (__instance is not Dialog_BeginGravshipLaunch)
				return;
			float overflow = (float)descHeight.GetValue(__instance) - __0.height;
			ref var rect = ref __instance.windowRect;
			float grow = Mathf.Min(overflow, UI.screenHeight - rect.height);
			if (grow < 1f)
				return;
			rect.height += grow;
			rect.y = Mathf.Max(0f, rect.y - grow / 2f);
		}
	}

	// ---- Vanilla Odyssey: "not airtight" launch warning from a diagonal neighbour ------------------------------------
	// VacuumUtility.IsRoomAirtight (only caller: Building_GravEngine.GetOrbitalWarnings) walks Room.BorderCells, which
	// yields all 8 neighbours of every room cell. Any edifice there that is not airtight by def and has a neighbour in
	// an open room fails the room, also when it is no part of the room's shell: a building in an unroofed bay or
	// outside the hull that touches an indoor cell only corner to corner, through a wall corner. Seen 2026-12-07: an
	// AC compressor in the unroofed shuttle bay, diagonal to a cell of the room behind the bay's corner, gave "Some
	// exterior walls or doors are not airtight" on every launch of a sealed ship. Rooms exchange air through cardinal
	// neighbours only, so read Room.BorderCellsCardinal instead.
	static class AirtightCheckCardinalOnly
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("Verse.VacuumUtility:IsRoomAirtight") is { } airtight)
				harmony.Patch(airtight, transpiler: new HarmonyMethod(typeof(AirtightCheckCardinalOnly), nameof(CardinalBorder)));
		}

		static IEnumerable<CodeInstruction> CardinalBorder(IEnumerable<CodeInstruction> instructions)
		{
			var all = AccessTools.PropertyGetter(typeof(Room), nameof(Room.BorderCells));
			var codes = instructions.ToList();
			var calls = codes.Where(c => c.Calls(all)).ToList();
			if (calls.Count != 1)
				Log.Error($"[Harmony3StrictCompat] airtight check: expected one Room.BorderCells call in VacuumUtility.IsRoomAirtight, found {calls.Count}");
			else
				calls[0].operand = AccessTools.PropertyGetter(typeof(Room), nameof(Room.BorderCellsCardinal));
			return codes;
		}
	}

	// ---- Vanilla Gravship Expanded: vac barrier color buttons flicker ------------------------------------------------
	// Building_VacBarrier_Recolorable.GetGizmos yields "Change color", "Copy color" and "Paste color" only on the first
	// GetGizmos call of a frame (static LastBarrierGizmoUpdateFrameCount = Time.frameCount), meant to show them once for
	// a multi-selection. Vanilla's gizmo grid gathers once per frame, but any other caller earlier in the same frame
	// (a mod's hotkey or selection helper, the bridge) uses up that call, so the grid of that frame has no color buttons
	// and "Build copy" moves left; the bar flickers between the two layouts, also while paused (seen 2026-12-06).
	// Set the field before each call instead: the first selected recolorable barrier always yields them (its
	// ExtraSelectedBarriers covers the whole selection), every other barrier never does.
	static class VgeVacBarrierColorGizmos
	{
		static Type barrierType;
		static FieldInfo lastFrame;

		internal static void Init(Harmony harmony)
		{
			Harmony3StrictCompatMod.Target("VanillaGravshipExpanded.Building_VacBarrier_Recolorable+<GetGizmos>d__18:MoveNext"); // fingerprint only: the frame check
			if (Harmony3StrictCompatMod.Target("VanillaGravshipExpanded.Building_VacBarrier_Recolorable:GetGizmos") is not { } gizmos) return;
			barrierType = gizmos.DeclaringType;
			lastFrame = AccessTools.Field(barrierType, "LastBarrierGizmoUpdateFrameCount");
			if (lastFrame == null) { Log.Error("[Harmony3StrictCompat] VGE vac barrier: LastBarrierGizmoUpdateFrameCount not found"); return; }
			harmony.Patch(gizmos, prefix: new HarmonyMethod(typeof(VgeVacBarrierColorGizmos), nameof(FirstSelectedYields)));
		}

		static void FirstSelectedYields(Thing __instance)
		{
			object first = null;
			foreach (object o in Find.Selector.SelectedObjectsListForReading)
				if (barrierType.IsInstanceOfType(o)) { first = o; break; }
			lastFrame.SetValue(null, first == __instance ? -1 : Time.frameCount);
		}
	}

	// ---- Vanilla Odyssey, two grav engines on one map (Gravship Fleet, VGE gravjumper): nested flood fill ---------------
	// Building_GravEngine.UpdateSubstructureIfNeeded flood-fills from the engine; the pass check calls
	// GravshipUtility.InsideFootprint, which asks every footprint maker CompGravshipFacility.CanBeActive, which reads
	// the substructure of that part's engine. With one engine that read is a no-op (its dirty flag is already cleared).
	// With a second engine that is dirty too, the read starts a second fill on the map's one FloodFiller: the game logs
	// "Nested FloodFill calls are not allowed", the inner fill empties the shared open queue, and the outer engine
	// keeps a cut-short substructure until it is dirtied again (66 errors on 2026-12-05/06 with a gravship and a VGE
	// gravjumper on the home map; a second route starts from the hull layers regenerated at the end of an update).
	// The nested update now runs on a spare FloodFiller (Map.floodFiller is swapped for its duration), so both fills
	// finish and the order of work is as before. A first try (c1152df) skipped the nested update and left the second
	// engine dirty; the game then froze for tens of seconds after loading (2026-12-06, user report; suspected: Gravship
	// Fleet's ShipResolver floods on its own for every dirty engine). Do not leave an engine dirty.
	static class GravEngineNoNestedSubstructureUpdate
	{
		static int depth;
		static FloodFiller spare;
		static Map spareMap;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("RimWorld.Building_GravEngine:UpdateSubstructureIfNeeded") is { } update)
				harmony.Patch(update, prefix: new HarmonyMethod(typeof(GravEngineNoNestedSubstructureUpdate), nameof(OwnFillerWhenNested)),
					finalizer: new HarmonyMethod(typeof(GravEngineNoNestedSubstructureUpdate), nameof(Done)));
		}

		// __state: null = not counted, the engine's map = counted, a FloodFiller = counted and that filler must go back.
		static void OwnFillerWhenNested(Building_GravEngine __instance, ref object __state)
		{
			Map map = __instance.Map;
			if (!__instance.substructureDirty || map == null) return;
			__state = map;
			if (depth++ == 0) return;
			__state = map.floodFiller;
			if (depth == 2)
			{
				if (spareMap != map) { spare = new FloodFiller(map); spareMap = map; }
				map.floodFiller = spare;
			}
			else
				map.floodFiller = new FloodFiller(map);
		}

		static void Done(Building_GravEngine __instance, object __state)
		{
			if (__state == null) return;
			depth--;
			if (__state is FloodFiller outer && __instance.Map is { } map) map.floodFiller = outer;
		}
	}

	// ---- VFE Medieval 2 mannequin stand + Better Workbench Management: bills cannot be pasted ------------------------
	// A workbench linked to a mannequin stand gets "contracted" recipes (90% ingredients). RecipePatches.ContractedRecipe
	// makes a new RecipeDef clone on every call and keeps no original-to-clone map, and while the bills tab is open the
	// bench's AllRecipes is swapped to a separate list of clones. BWM's paste check (BillCopyPaste.CanWorkTableDoRecipeNow)
	// is AllRecipes.Contains(bill.recipe), an identity test a clone never passes, so no paste button shows once a
	// copied bill comes from, or goes to, a mannequin-linked bench (seen 2026-12-05 on steel electric tailor benches).
	// ContractedRecipe now returns one clone per recipe; BWM's check takes whichever form of the copied recipe (original
	// or clone) the bench lists; after a BWM paste into a bench without a mannequin its bills get the original recipe
	// back, so the 90% clone does not leak (a bench with a mannequin is re-contracted by VFE Medieval 2's AddBill postfix).
	static class Vfem2ContractedRecipePaste
	{
		static readonly Dictionary<RecipeDef, RecipeDef> clones = new(), originals = new();
		static ThingDef mannequin;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("VFEMedieval.RecipePatches:ContractedRecipe") is not { } contract) return;
			harmony.Patch(contract, prefix: new HarmonyMethod(typeof(Vfem2ContractedRecipePaste), nameof(ReuseClone)),
				postfix: new HarmonyMethod(typeof(Vfem2ContractedRecipePaste), nameof(RecordClone)));
			if (Harmony3StrictCompatMod.Target("ImprovedWorkbenches.BillCopyPaste:CanWorkTableDoRecipeNow") is { } canDo)
				harmony.Patch(canDo, prefix: new HarmonyMethod(typeof(Vfem2ContractedRecipePaste), nameof(MatchBenchRecipe)));
			if (Harmony3StrictCompatMod.Target("ImprovedWorkbenches.BillCopyPaste:DoPasteInto", args: new[] { typeof(Building_WorkTable), typeof(bool) }) is { } paste)
				harmony.Patch(paste, postfix: new HarmonyMethod(typeof(Vfem2ContractedRecipePaste), nameof(RestoreOriginals)));
		}

		static bool ReuseClone(RecipeDef recipe, ref RecipeDef __result)
		{
			if (recipe == null || !clones.TryGetValue(recipe, out var clone)) return true;
			__result = clone;
			return false;
		}

		static void RecordClone(RecipeDef recipe, RecipeDef __result)
		{
			if (recipe == null || __result == null || __result == recipe || clones.ContainsKey(recipe)) return;
			clones[recipe] = __result;
			originals[__result] = recipe;
		}

		static void MatchBenchRecipe(Building_WorkTable workTable, ref RecipeDef recipe)
		{
			if (recipe == null || clones.Count == 0) return;
			var original = originals.TryGetValue(recipe, out var o) ? o : recipe;
			var all = workTable.def.AllRecipes;
			if (all == null || all.Contains(recipe) || !clones.TryGetValue(original, out var clone)) return;
			if (all.Contains(original)) recipe = original;
			else if (all.Contains(clone)) recipe = clone;
		}

		static void RestoreOriginals(Building_WorkTable workTable)
		{
			if (originals.Count == 0 || workTable?.BillStack == null) return;
			mannequin ??= DefDatabase<ThingDef>.GetNamedSilentFail("VFEM2_MannequinStand");
			if (workTable.GetComp<CompAffectedByFacilities>()?.LinkedFacilitiesListForReading.Any(f => f.def == mannequin) == true) return;
			foreach (var bill in workTable.BillStack.Bills)
				if (bill.recipe != null && originals.TryGetValue(bill.recipe, out var original)) bill.recipe = original;
		}
	}

	// ---- Replace Stuff: a bench cannot be replaced by the same bench in another material ------------------------------
	// Vanilla benches with PlaceWorker_PreventInteractionSpotOverlap (electric and hand tailoring bench, butcher table,
	// most others) reject a steel blueprint over a wooden one: the old bench's interaction spot is the new one's.
	// Replace Stuff's IgnoreInteractionSpotOverlap only skips the old thing for a new-def replacement (NewThing.CanReplace
	// is false for the same built def), not for its own same-def stuff swap. Benches without this placeworker (VFE electric
	// butcher table) were never affected. When the check fails and a building of the same def stands at the same cell and
	// rotation, the check runs again ignoring that building, so other overlaps still block placement.
	static class ReplaceStuffSameDefInteractionSpot
	{
		internal static void Init(Harmony harmony)
		{
			if (AccessTools.TypeByName("Replace_Stuff.NewThing.IgnoreInteractionSpotOverlap") == null) return;
			if (Harmony3StrictCompatMod.Target("RimWorld.PlaceWorker_PreventInteractionSpotOverlap:AllowsPlacing") is { } allows)
				harmony.Patch(allows, postfix: new HarmonyMethod(typeof(ReplaceStuffSameDefInteractionSpot), nameof(IgnoreReplacedBuilding)));
		}

		static void IgnoreReplacedBuilding(PlaceWorker_PreventInteractionSpotOverlap __instance, ref AcceptanceReport __result,
			BuildableDef checkingDef, IntVec3 loc, Rot4 rot, Map map, Thing thingToIgnore, Thing thingToPlace)
		{
			if (__result.Accepted || thingToIgnore != null || map == null || checkingDef is not ThingDef { MadeFromStuff: true } def) return;
			foreach (var old in loc.GetThingList(map))
				if (old.def == def && old.Position == loc && old.Rotation == rot)
				{
					__result = __instance.AllowsPlacing(checkingDef, loc, rot, map, old, thingToPlace);
					return;
				}
		}
	}

	// ---- Gravship Fleet: launch hold stops visitors the launch told to leave ---------------------------------------
	// While a launch ritual runs, FleetLaunchHold (every tick since the 2026-12-15 DLL, every 15 ticks before) stops any pawn on the hull walking to a cell off
	// the ship and puts it on Wait_MaintainPosture; only ritual participants and drafted pawns are exempt. The ritual
	// itself sends non-hostile visitors off the ship (Building_GravEngine.pawnsToLeave, job LeaveShip), so those still
	// aboard were stopped a few ticks in; the LeaveShip goto then ended aboard, CheckFailedToBoardOrLeave said "X cannot
	// exit" and dropped them from the list, and they flew off with the ship. Seen 2026-11-24 with two Itundi caravan
	// guards (gravleave probe: LeaveShip ended by FleetLaunchHold.Hold at ritual tick 3). Leave LeaveShip alone.
	static class FleetHoldLetsLeaversGo
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("GravshipFleet.FleetLaunchHold:Hold") is { } hold)
				harmony.Patch(hold, prefix: new HarmonyMethod(typeof(FleetHoldLetsLeaversGo), nameof(SkipLeaving)));
		}

		static bool SkipLeaving(Pawn pawn) => pawn?.CurJobDef != JobDefOf.LeaveShip;
	}

	// ---- Vanilla (Odyssey, + Gravship Fleet): player pawns on the ship that are not crew leave at launch -----------
	// The launch ritual only moves visitors off the ship (pawnsToLeave) and, with their boxes ticked, colony animals
	// and mechs on (pawnsToBoard). A colonist, slave, animal or mech standing on the hull that is not crew is left
	// alone and flies off with the ship; with Gravship Fleet its FleetLaunchHold even stops such a pawn every 15 ticks
	// when it walks to a cell off the hull and puts it on "standing" (seen 2026-11-28: Dragon, woozy after surgery,
	// tried to reach a hospital bed off the ship and stood until launch). Personal tweak on the user's request: once
	// the ritual has started, every spawned player pawn on this engine's substructure that is not drafted, downed, in a
	// mental state or a lord (crew and pilots are in the ritual lord), not roped and not already told to board, goes
	// into pawnsToLeave like a visitor, if it can reach a spot off the ship. The ritual then waits for them to step
	// off, Gravship Fleet's hold already lets LeaveShip through (FleetHoldLetsLeaversGo), and they stand off the ship
	// until the launch, so they cannot walk back aboard. A pawn that walks aboard after the start (seen the same day: a
	// turbocleaner gliding in to clean filth, then held "standing" by Gravship Fleet) is caught by the same sweep every
	// 60 ticks from the ritual's only stage-end check (StageEndTrigger_RoleArrivedAndSpectatorsOnSubstructure), which
	// runs every tick until the launch.
	// Better Gravship Launch has its own "leave ship" checkbox in the launch window (LeaveShip.SendOff, same idea);
	// with that mod loaded this tweak stands down so the checkbox alone decides (user's choice, 2026-12-10).
	static class GravshipNonCrewLeave
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("BetterGravshipLaunch.LeaveShip:SendOff", optional: true) != null)
			{
				Log.Message("[Harmony3StrictCompat] Gravship launch: Better Gravship Launch is loaded, its leave-ship checkbox replaces the non-crew send-off");
				return;
			}
			if (Harmony3StrictCompatMod.Target("RimWorld.RitualBehaviorWorker_GravshipLaunch:TryExecuteOn") is { } execute)
				harmony.Patch(execute, postfix: new HarmonyMethod(typeof(GravshipNonCrewLeave), nameof(AtStart)) { priority = Priority.Last });
			if (Harmony3StrictCompatMod.Target("RimWorld.StageEndTrigger_RoleArrivedAndSpectatorsOnSubstructure:ArrivedCheck") is { } arrived)
				harmony.Patch(arrived, postfix: new HarmonyMethod(typeof(GravshipNonCrewLeave), nameof(WhileWaiting)));
			if (Harmony3StrictCompatMod.Target("RimWorld.RitualOutcomeEffectWorker_GravshipLaunch:Apply") is { } apply
				&& Harmony3StrictCompatMod.Target("RimWorld.GravshipUtility:GenerateGravship") is { } generate)
			{
				harmony.Patch(apply, postfix: new HarmonyMethod(typeof(GravshipNonCrewLeave), nameof(RememberCrew)));
				harmony.Patch(generate, prefix: new HarmonyMethod(typeof(GravshipNonCrewLeave), nameof(AtTakeoff)));
			}
		}

		// The ritual ends when everyone is in place, and its cleanup clears pawnsToLeave and pawnsToBoard: the crowd sent
		// off the ship and the crew are free again. The ship is only lifted off the map after the destination is picked
		// on the world map, the confirmation, the camera pan and a long event, and the map ticks through all of that
		// unless the player pauses. Seen 2026-12-13, twice in a row: a crew member had walked off again and was left
		// behind, then a colonist not on the manifest walked back aboard and flew along. So the launch remembers who was
		// crew (ritual participants and the animals and mechs told to board), and in the call that lifts the ship every
		// player pawn on the wrong side is moved in place: no walking, there are no ticks left for it.
		static Building_GravEngine launching;
		static HashSet<Pawn> crew;

		static void RememberCrew(LordJob_Ritual jobRitual)
		{
			var engine = jobRitual?.selectedTarget.Thing?.TryGetComp<CompPilotConsole>()?.engine;
			if (engine?.launchInfo == null || jobRitual.assignments == null) return;
			launching = engine;
			crew = new HashSet<Pawn>(jobRitual.assignments.Participants);
			if (engine.pawnsToBoard != null) crew.UnionWith(engine.pawnsToBoard);
		}

		static void AtTakeoff(Building_GravEngine engine)
		{
			if (engine == null || engine != launching || crew == null || engine.Map == null) return;
			var aboard = crew;
			launching = null;
			crew = null;
			var hull = engine.ValidSubstructure;
			var moved = new List<string>();
			foreach (var pawn in engine.Map.mapPawns.SpawnedPawnsInFaction(Faction.OfPlayer).ToList())
			{
				bool isCrew = aboard.Contains(pawn), onHull = hull.Contains(pawn.Position);
				if (isCrew == onHull || pawn.Downed || pawn.RaceProps.IsDrone || pawn.roping?.IsRopedByPawn == true) continue;
				if (!isCrew && (pawn.Drafted || pawn.InMentalState || pawn.GetLord() != null)) continue;
				IntVec3 spot;
				if (!(isCrew ? GravshipUtility.TryFindSpotOnGravship(pawn, engine, out spot) : GravshipUtility.TryFindSpotOffGravship(pawn, engine, out spot))) continue;
				if (hull.Contains(spot) != isCrew) continue;
				pawn.Position = spot;
				pawn.Notify_Teleported();
				moved.Add(pawn.LabelShort + (isCrew ? " (crew, aboard)" : " (off)"));
			}
			if (moved.Count > 0)
				Log.Message($"[Harmony3StrictCompat] Gravship launch: {moved.Count} pawns moved at takeoff, they had walked on or off the ship after the ritual ended ({string.Join(", ", moved)})");
		}

		static void AtStart(TargetInfo target, RitualRoleAssignments assignments) => SendNonCrewOff(target, assignments, "");

		// The game's check has already answered when this runs. It only says "ready" on a 60th tick, the tick of this
		// sweep, so a pawn that walked aboard since the last sweep was added to pawnsToLeave after the answer and
		// flew off with the ship (2026-12-13: White, sent off in the tick the launch began). The answer is taken back.
		static void WhileWaiting(LordJob_Ritual ritual, ref bool __result)
		{
			if (ritual != null && Find.TickManager.TicksGame % 60 == 0
				&& SendNonCrewOff(ritual.selectedTarget, ritual.assignments, " after walking aboard during the launch ritual"))
				__result = false;
		}

		static bool SendNonCrewOff(TargetInfo target, RitualRoleAssignments assignments, string when)
		{
			var engine = target.Thing?.TryGetComp<CompPilotConsole>()?.engine;
			if (engine?.Map == null || engine.pawnsToLeave == null) return false;
			var hull = engine.ValidSubstructure;
			// Drones (hunter, wasp, sentry) have no board-or-leave job in their think tree. One in pawnsToLeave stays on
			// the hull and the ritual waits for it for ever (2026-12-13: two hunter drones, launch never began).
			engine.pawnsToLeave.RemoveWhere(p => p.RaceProps.IsDrone);
			var sent = new List<string>();
			foreach (var pawn in engine.Map.mapPawns.SpawnedPawnsInFaction(Faction.OfPlayer).ToList())
			{
				if (pawn.Downed || pawn.Drafted || pawn.InMentalState || pawn.RaceProps.IsDrone || pawn.GetLord() != null || !hull.Contains(pawn.Position)) continue;
				if (assignments != null && assignments.PawnParticipating(pawn)) continue;
				if (engine.pawnsToBoard?.Contains(pawn) == true || engine.pawnsToLeave.Contains(pawn)) continue;
				if (pawn.roping?.IsRopedByPawn == true) continue;
				if (!GravshipUtility.TryFindSpotOffGravship(pawn, engine, out _)) continue;
				engine.pawnsToLeave.Add(pawn);
				pawn.jobs?.EndCurrentJob(JobCondition.InterruptForced);
				sent.Add(pawn.LabelShort);
			}
			if (sent.Count > 0)
				Log.Message($"[Harmony3StrictCompat] Gravship launch: {sent.Count} pawns on the ship that are not crew sent off it{when} ({string.Join(", ", sent)})");
			return sent.Count > 0;
		}
	}

	// ---- Better Abandoned Settlements + Vanilla Gravship Expanded: "Keep the maps a gravship leaves behind" ignored --
	// BAS tells a gravship launch from a plain abandon by a flag it raises only inside vanilla
	// GravshipUtility.AbandonMap (prefix + finalizer), and with keepGravship off it skips storing the map. VGE's
	// TakeoffEnded prefix sets mapHasGravAnchor, so vanilla never calls AbandonMap; "Discard map" (or VGE's no-dialog
	// branch) runs its own AbandonTile, which calls Settlement.Abandon(false) directly. BAS saw a normal abandon and
	// kept every landing site (three "The Flying Shark landing site" kept settlements by 2026-11-24). Run BAS's own
	// launch-flag prefix and finalizer around AbandonTile too.
	static class BasGravshipFlagForVge
	{
		internal static void Init(Harmony harmony)
		{
			var prefix = Harmony3StrictCompatMod.Target("BetterAbandonedSettlements.Patches:AbandonMapPrefix");
			var finalizer = Harmony3StrictCompatMod.Target("BetterAbandonedSettlements.Patches:AbandonMapFinalizer");
			if (prefix == null || finalizer == null) return;
			if (Harmony3StrictCompatMod.Target("VanillaGravshipExpanded.WorldComponent_GravshipController_TakeoffEnded_Patch+<>c__DisplayClass0_0:<Prefix>g__AbandonTile|1") is { } abandonTile)
				harmony.Patch(abandonTile, prefix: new HarmonyMethod(prefix), finalizer: new HarmonyMethod(finalizer));
		}
	}

	// ---- Vanilla Gravship Expanded: launch warning lists pawns that stay safely behind (personal tweak) ----------
	// GravshipUtility.PreLaunchConfirmation always opens a confirmation and lists every player pawn and animal off the
	// gravship as "will be left behind". With VGE that loss does not happen when the map is kept: its TakeoffEnded
	// prefix keeps the map whenever a grav anchor is on it, or (unless the scenario forbids keeping the map) a colonist
	// stays (MapPawns.AnyPawnBlockingMapRemoval -> ShouldAlwaysKeepThisMap). Animals, prisoners or mechs alone do not
	// keep it: VGE then asks keep or discard, so their warning stays.
	// In that kept case the people and animal lists are dropped (the first two List<Pawn>.Count checks read 0), and if
	// nothing else is left to warn about (kidnapped pawns, buildings off the ship, substructure problems) the launch runs
	// without the dialog: the launch ritual window was already the confirmation. The only caller is the launch ritual's
	// RitualOutcomeEffectWorker_GravshipLaunch.Apply; the launch action is held until Apply has returned (after VGE's
	// postfix fills its ExtendedLaunchInfo), as a click on the dialog would. Called from anywhere else, the dialog shows.
	static class GravshipLaunchKeptMapNoWarning
	{
		static Func<MapParent, bool> canEverKeep;
		static Map launchMap;
		static bool hideLists, inRitual;
		static Action pending;

		internal static void Init(Harmony harmony)
		{
			var confirm = Harmony3StrictCompatMod.Target("RimWorld.GravshipUtility:PreLaunchConfirmation");
			var keep = Harmony3StrictCompatMod.Target("VanillaGravshipExpanded.WorldComponent_GravshipController_TakeoffEnded_Patch:CanEverKeepThisMap");
			var apply = Harmony3StrictCompatMod.Target("RimWorld.RitualOutcomeEffectWorker_GravshipLaunch:Apply");
			if (confirm == null || keep == null || apply == null
				|| Harmony3StrictCompatMod.Target("VanillaGravshipExpanded.WorldComponent_GravshipController_TakeoffEnded_Patch:Prefix") == null
				|| Harmony3StrictCompatMod.Target("VanillaGravshipExpanded.WorldComponent_GravshipController_TakeoffEnded_Patch:ShouldAlwaysKeepThisMap") == null)
				return;
			canEverKeep = (Func<MapParent, bool>)keep.CreateDelegate(typeof(Func<MapParent, bool>));
			harmony.Patch(confirm,
				prefix: new HarmonyMethod(typeof(GravshipLaunchKeptMapNoWarning), nameof(Begin)),
				transpiler: new HarmonyMethod(typeof(GravshipLaunchKeptMapNoWarning), nameof(Rewire)),
				finalizer: new HarmonyMethod(typeof(GravshipLaunchKeptMapNoWarning), nameof(End)));
			harmony.Patch(apply,
				prefix: new HarmonyMethod(typeof(GravshipLaunchKeptMapNoWarning), nameof(RitualBegin)),
				postfix: new HarmonyMethod(typeof(GravshipLaunchKeptMapNoWarning), nameof(RitualLaunch)) { priority = Priority.Last },
				finalizer: new HarmonyMethod(typeof(GravshipLaunchKeptMapNoWarning), nameof(RitualEnd)));
		}

		static void RitualBegin()
		{
			inRitual = true;
			pending = null;
		}

		static void RitualLaunch()
		{
			var launch = pending;
			pending = null;
			launch?.Invoke();
		}

		static void RitualEnd()
		{
			inRitual = false;
			pending = null;
		}

		static void Begin(Building_GravEngine engine)
		{
			launchMap = engine?.Map;
			hideLists = false;
		}

		static void End()
		{
			launchMap = null;
			hideLists = false;
		}

		static IEnumerable<CodeInstruction> Rewire(IEnumerable<CodeInstruction> instructions)
		{
			var codes = instructions.ToList();
			var count = AccessTools.PropertyGetter(typeof(List<Pawn>), nameof(List<Pawn>.Count));
			var add = AccessTools.Method(typeof(WindowStack), nameof(WindowStack.Add));
			var counts = codes.Where(c => c.Calls(count)).ToList();
			var adds = codes.Where(c => c.Calls(add)).ToList();
			if (counts.Count != 3 || adds.Count != 1)
			{
				Log.Error($"[Harmony3StrictCompat] GravshipUtility.PreLaunchConfirmation changed ({counts.Count} pawn list counts, {adds.Count} window adds): launch warning left as it is");
				return codes;
			}
			counts[0].opcode = OpCodes.Call;
			counts[0].operand = AccessTools.Method(typeof(GravshipLaunchKeptMapNoWarning), nameof(PeopleCount));
			counts[1].opcode = OpCodes.Call;
			counts[1].operand = AccessTools.Method(typeof(GravshipLaunchKeptMapNoWarning), nameof(AnimalCount));
			adds[0].opcode = OpCodes.Call;
			adds[0].operand = AccessTools.Method(typeof(GravshipLaunchKeptMapNoWarning), nameof(ShowOrLaunch));
			return codes;
		}

		// People left behind (player humanlikes off the ship, then prisoners): decides whether the map is kept.
		static int PeopleCount(List<Pawn> people)
		{
			hideLists = launchMap?.Parent != null && (launchMap.listerThings.AnyThingWithDef(ThingDefOf.GravAnchor)
				|| (canEverKeep(launchMap.Parent) && people.Any(p => p.IsColonist && !p.Dead)));
			return hideLists ? 0 : people.Count;
		}

		static int AnimalCount(List<Pawn> animals) => hideLists ? 0 : animals.Count;

		static void ShowOrLaunch(WindowStack stack, Window window)
		{
			if (hideLists && inRitual && window is Dialog_MessageBox box && box.buttonAAction != null
				&& box.text.RawText == "ConfirmGravEngineLaunch".Translate().RawText)
			{
				pending = box.buttonAAction;
				return;
			}
			stack.Add(window);
		}
	}

	// ---- Giddy-Up 2: animals carrying a downed pawn are picked as mounts ------------------------------------
	// MountUtility stops the chosen animal's job the moment a rider takes the Mount job, however far away the rider
	// is. IsMountable only refuses animals whose job is in its private BusyJobs set, and vanilla's Rescue (trained
	// animals, JobGiver_RescueNearby) is not in it: a rescuing animal dropped its bleeding patient and waited for a
	// rider three screens away (2026-11-15). Add Rescue to that set: every IsMountable caller (auto-mount, reserved
	// mount re-check, right-click menu, which then shows "busy") skips the animal until the rescue ends.
	[StaticConstructorOnStartup]
	static class GiddyUpRescueIsBusy
	{
		static GiddyUpRescueIsBusy()
		{
			var type = AccessTools.TypeByName("GiddyUp.IsMountableUtility");
			if (type == null) return;
			if (AccessTools.Field(type, "BusyJobs")?.GetValue(null) is HashSet<JobDef> busy)
				busy.Add(JobDefOf.Rescue);
			else
				Log.Error("[Harmony3StrictCompat] GiddyUp.IsMountableUtility.BusyJobs changed: rescuing animals can be picked as mounts again");
		}
	}

	// ---- Weapons with two equipment comps --------------------------------------------------------------------
	// A gun def that adds CompProperties_EquippableAbility(Reloadable) without <comps Inherit="False"> also inherits
	// BaseWeapon's plain CompEquippable (vanilla's Hellcat uses Inherit="False" for exactly this). Both comps save a
	// verbTracker with the same CompEquippable_<id>_N load IDs, so every such weapon in a save logs "Exception registering
	// ... in loaded object directory" on load, and GetComp<CompEquippable> returns the plain one. Seen: Pulse Weaponry
	// DV_PulseRifle (1.6 build). Drop the plain comp when a subclass is present; the extra saved verbTracker is ignored.
	// ---- Useful Marks: "Considered guilty" and "Missing body part" mark conditions (Source/UsefulMarks) ----
	// Those classes derive from a Useful Marks type, so they sit in a DLL of their own that RimWorld does not load itself.
	// Load it once every mod is in, and list it with this mod's assemblies so a saved mark finds the class by name.
	[StaticConstructorOnStartup]
	static class LoadUsefulMarksAddon
	{
		static LoadUsefulMarksAddon()
		{
			if (!ModsConfig.IsActive("Andromeda.UsefulMarks")) return;
			try
			{
				var pack = LoadedModManager.GetMod<Harmony3StrictCompatMod>().Content;
				var path = Path.Combine(pack.RootDir, "Compat", "Harmony3StrictCompat.UsefulMarks.dll");
				if (!File.Exists(path)) return;
				var addon = Assembly.Load(File.ReadAllBytes(path));
				pack.assemblies.loadedAssemblies.Add(addon);
				addon.GetType("Harmony3StrictCompat.UsefulMarksCompat.RegisterConditions").GetMethod("Run").Invoke(null, null);
			}
			catch (Exception e)
			{
				Log.Warning("[Harmony3StrictCompat] Useful Marks extra conditions not loaded: " + e);
			}
		}
	}

	// ---- Vehicle Framework add-on (Source/Vehicles): Too Many Mods' Merchant Guild landing rules ----
	// Loaded only when TMM's failing patch class was found and skipped, which also means Vehicle Framework and
	// VFE Medieval 2 are active.
	[StaticConstructorOnStartup]
	static class LoadVehiclesAddon
	{
		static LoadVehiclesAddon()
		{
			if (!Harmony3StrictCompatMod.tmmGuildSkipped) return;
			try
			{
				var pack = LoadedModManager.GetMod<Harmony3StrictCompatMod>().Content;
				var path = Path.Combine(pack.RootDir, "Compat", "Harmony3StrictCompat.Vehicles.dll");
				var addon = Assembly.Load(File.ReadAllBytes(path));
				addon.GetType("Harmony3StrictCompat.VehiclesCompat.TmmMerchantGuild").GetMethod("Run").Invoke(null, null);
				Log.Message("[Harmony3StrictCompat] Too Many Mods Merchant Guild vehicle patches replaced for Vehicle Framework 1.7");
			}
			catch (Exception e)
			{
				Log.Error("[Harmony3StrictCompat] Too Many Mods Merchant Guild vehicle patches not replaced: " + e);
			}
		}
	}

	[StaticConstructorOnStartup]
	static class DedupeEquippableComps
	{
		static DedupeEquippableComps()
		{
			var fixedDefs = new List<string>();
			foreach (var def in DefDatabase<ThingDef>.AllDefs)
			{
				if (def.comps == null || !def.comps.Any(c => c.compClass != typeof(CompEquippable) && typeof(CompEquippable).IsAssignableFrom(c.compClass)))
					continue;
				if (def.comps.RemoveAll(c => c.compClass == typeof(CompEquippable)) > 0)
					fixedDefs.Add(def.defName);
			}
			if (fixedDefs.Count > 0)
				Log.Message($"[Harmony3StrictCompat] dropped duplicate plain CompEquippable from {fixedDefs.Count} weapon(s): {string.Join(", ", fixedDefs)}");
		}
	}

	// Reflection for Harmony3StrictCompatMod.PipeTapDrainCell / PipeTapOverMaxUnstored (VE PipeSystem taps and drains).
	static class PipeTapsAndDrains
	{
		static Type tapComp, drainComp;
		static AccessTools.FieldRef<object, int> tapMax;     // CompConvertToThing.maxHeldThingStackSize (the tap's +/- setting)
		static PropertyInfo netOf, netFree;                  // CompResource.PipeNet, PipeNet.AvailableCapacity
		static FieldInfo netStorages;                        // PipeNet.storages
		static FieldInfo drainRatio;                         // CompProperties_ConvertThingToResource.ratio (resource per item)
		static HashSet<ThingDef> taps, drains;               // filled once defs are loaded

		internal static bool Init()
		{
			tapComp = AccessTools.TypeByName("PipeSystem.CompConvertToThing");
			drainComp = AccessTools.TypeByName("PipeSystem.CompConvertToResource");
			var net = AccessTools.TypeByName("PipeSystem.PipeNet");
			if (tapComp == null || drainComp == null || net == null)
				return false;
			netOf = AccessTools.Property(AccessTools.TypeByName("PipeSystem.CompResource"), "PipeNet");
			netFree = AccessTools.Property(net, "AvailableCapacity");
			netStorages = AccessTools.Field(net, "storages");
			drainRatio = AccessTools.Field(AccessTools.TypeByName("PipeSystem.CompProperties_ConvertThingToResource"), "ratio");
			if (AccessTools.Field(tapComp, "maxHeldThingStackSize") == null || netOf == null || netFree == null || netStorages == null)
			{
				Log.Error("[Harmony3StrictCompat] PipeSystem changed (tap max or PipeNet members missing); tap and drain hauling fix not applied.");
				return false;
			}
			tapMax = AccessTools.FieldRefAccess<int>(tapComp, "maxHeldThingStackSize");
			LongEventHandler.ExecuteWhenFinished(() =>
			{
				bool Has(ThingDef d, Type comp) => d.comps?.Any(c => comp.IsAssignableFrom(c.compClass)) == true;
				var storage = DefDatabase<ThingDef>.AllDefs.Where(d => typeof(Building_Storage).IsAssignableFrom(d.thingClass)).ToList();
				drains = [.. storage.Where(d => Has(d, drainComp))];
				taps = [.. storage.Where(d => Has(d, tapComp))];
			});
			return true;
		}

		internal static bool Watched(ThingDef def, out bool tap)
		{
			tap = taps?.Contains(def) == true;
			return tap || drains?.Contains(def) == true;
		}

		static ThingComp Comp(Building_Storage b, Type type)
		{
			foreach (var c in b.AllComps)
				if (type.IsInstanceOfType(c))
					return c;
			return null;
		}

		internal static int TapMax(Building_Storage tap, int stackLimit) =>
			Comp(tap, tapComp) is { } c ? Math.Min(tapMax(c), stackLimit) : stackLimit;

		internal static bool DrainHasRoom(Building_Storage drain, int needed) => DrainFreeItems(drain) >= Math.Max(needed, 1);

		// How many items the drain's network can still absorb (free tank space / the drain's item ratio); 0 without tanks.
		internal static int DrainFreeItems(Building_Storage drain)
		{
			if (Comp(drain, drainComp) is not { } c || netOf.GetValue(c) is not { } net || netStorages.GetValue(net) is not ICollection { Count: > 0 })
				return 0;
			int ratio = drainRatio != null && c.props != null && drainRatio.DeclaringType.IsInstanceOfType(c.props) ? Math.Max((int)drainRatio.GetValue(c.props), 1) : 1;
			return (int)((float)netFree.GetValue(net) / ratio);
		}
	}

	// ---- VRE Sanguophage: animalfeeders never drink animal hemogen packs on their own -----------------------
	// VRE gives corpsefeeders their own job giver (JobGiver_GetCorpseHemogen, drinks VRE_HemogenPack_Corpse), but
	// nothing does the same for VRE_HemogenPack_Animal: vanilla JobGiver_GetHemogen only looks for HemogenPack. So a
	// strigoi carrying animal packs lets hemogen hit 0. When the vanilla giver finds nothing (no prisoner to feed on, no
	// regular pack), an animalfeeder drinks animal packs the vanilla way: carried, then inventory, then the nearest
	// allowed one on the map, as many as fit below max hemogen. Regular packs and prisoners still come first.
	// VRE's corpse job giver is fingerprinted: if VRE reworks feeding, recheck whether this is still needed.
	[StaticConstructorOnStartup]
	static class AnimalfeederHemogenPacks
	{
		static readonly GeneDef animalFeeder = DefDatabase<GeneDef>.GetNamedSilentFail("VRE_AnimalFeeder");
		static readonly ThingDef animalPack = DefDatabase<ThingDef>.GetNamedSilentFail("VRE_HemogenPack_Animal");
		static readonly float packGain = animalPack?.ingestible?.outcomeDoers?.OfType<IngestionOutcomeDoer_OffsetHemogen>().FirstOrDefault()?.offset ?? 0f;

		static AnimalfeederHemogenPacks()
		{
			if (animalFeeder == null || animalPack == null || packGain <= 0f) return;
			Harmony3StrictCompatMod.Target("VanillaRacesExpandedSanguophage.JobGiver_GetCorpseHemogen:TryGiveJob");
			new Harmony("sammael.harmony3strictcompat").Patch(AccessTools.Method(typeof(JobGiver_GetHemogen), "TryGiveJob"),
				postfix: new HarmonyMethod(typeof(AnimalfeederHemogenPacks), nameof(DrinkAnimalPack)));
		}

		static void DrinkAnimalPack(Pawn pawn, ref Job __result)
		{
			if (__result != null || pawn.genes == null || !pawn.genes.HasActiveGene(animalFeeder)) return;
			var gene = pawn.genes.GetFirstGeneOfType<Gene_Hemogen>();
			if (gene == null || !gene.hemogenPacksAllowed || !gene.ShouldConsumeHemogenNow()) return;
			int want = Mathf.FloorToInt((gene.Max - gene.Value) / packGain);
			if (want <= 0) return;
			var pack = FindPack(pawn);
			if (pack == null) return;
			__result = JobMaker.MakeJob(JobDefOf.Ingest, pack);
			__result.count = Mathf.Min(pack.stackCount, want);
			__result.ingestTotalCount = true;
		}

		static Thing FindPack(Pawn pawn)
		{
			var carried = pawn.carryTracker.CarriedThing;
			if (carried != null && carried.def == animalPack) return carried;
			foreach (var t in pawn.inventory.innerContainer)
				if (t.def == animalPack) return t;
			return GenClosest.ClosestThing_Global_Reachable(pawn.Position, pawn.Map, pawn.Map.listerThings.ThingsOfDef(animalPack),
				PathEndMode.OnCell, TraverseParms.For(pawn), 9999f, t => pawn.CanReserve(t) && !t.IsForbidden(pawn));
		}
	}

	// ---- Sensible Bed Ownership: OwnedBed rescans every bed on every call ----------------------------------------
	// SBO replaces Pawn_Ownership.OwnedBed with Utility.GetMainBed(pawn), which filters every colonist bed on every
	// map for this owner (bedCache.Where(OwnersForReading.Contains).ToList()) and weighs them when there are several.
	// UI drawing, alerts and dozens of mods read OwnedBed: Circinus 2026-11-05 counted 200k-520k calls a minute,
	// 2.3-5.1% of frame, single calls up to 79 ms (150 beds: 123 colony, 27 Hospitality guest beds).
	// Remember SBO's answer per pawn, and only hand it back while nothing it depends on can have changed:
	//  - ownership epoch unchanged (bumped by every vanilla/mod assign, unassign, claim and unclaim method);
	//  - SBO's bed list is the same object and not marked dirty (bed built, destroyed, faction change);
	//  - same preferred bed, same map, the bed still spawned and still listing the pawn as owner;
	//  - at most 250 ticks old (catches anything else, e.g. substructure under a bed).
	// Every 64th hit is recomputed and compared; a mismatch is logged (first one in full) and the entry dropped.
	// A one-time line reports hits/misses/mismatches.
	// Threads: the parallel pawn pre-render jobs read OwnedBed too (Capture Expansion's LayingFacing/GetBodyPos
	// postfixes call IsRestrained -> OwnedBed for every pawn lying in a bed: 95 sleeping animals in animal beds cost
	// ~16 ms a frame, 2026-11-05), so the cache is a ConcurrentDictionary used from any thread. SBO's own bed list
	// (a HashSet rebuilt in place when dirty) is not thread-safe either: a worker reading it while another rebuilds
	// it threw "Collection was modified" inside ParallelGetPreRenderResults. AllAssignedBedsAndDeathrestCaskets now
	// runs under a lock.
	[StaticConstructorOnStartup]
	static class SboOwnedBedCache
	{
		struct Entry
		{
			public Building_Bed bed, preferred;
			public int epoch, tick;
			public Map map;
			public HashSet<Building_Bed> bedList;
		}

		static readonly System.Collections.Concurrent.ConcurrentDictionary<Pawn, Entry> cache = new();
		static readonly object bedListLock = new();
		static int epoch, hits, misses, mismatches, checks;
		static bool reported;
		[ThreadStatic] static bool bypass;
		static Func<Pawn, Building_Bed> mainBed, preferredBed;
		static AccessTools.FieldRef<HashSet<Building_Bed>> bedList;
		static AccessTools.FieldRef<bool> bedListDirty;

		static SboOwnedBedCache()
		{
			var utility = AccessTools.TypeByName("SensibleBedOwnership.Utility");
			if (utility == null) return;
			Harmony3StrictCompatMod.Target("SensibleBedOwnership.Patch_Pawn_Ownership_get_OwnedBed:Prefix");
			var allBeds = Harmony3StrictCompatMod.Target("SensibleBedOwnership.Utility:AllAssignedBedsAndDeathrestCaskets");
			var getMain = Harmony3StrictCompatMod.Target("SensibleBedOwnership.Utility:GetMainBed", args: [typeof(Pawn)]);
			var getPreferred = AccessTools.DeclaredMethod(utility, "GetPreferredBed", [typeof(Pawn)]);
			if (allBeds == null || getMain == null || getPreferred == null || AccessTools.DeclaredField(utility, "bedCache")?.FieldType != typeof(HashSet<Building_Bed>)
				|| AccessTools.DeclaredField(utility, "bedCacheDirty")?.FieldType != typeof(bool))
			{
				Log.Error("[Harmony3StrictCompat] Sensible Bed Ownership changed its bed lookup: OwnedBed cache not applied, recheck it");
				return;
			}
			mainBed = AccessTools.MethodDelegate<Func<Pawn, Building_Bed>>(getMain);
			preferredBed = AccessTools.MethodDelegate<Func<Pawn, Building_Bed>>(getPreferred);
			bedList = AccessTools.StaticFieldRefAccess<HashSet<Building_Bed>>(AccessTools.DeclaredField(utility, "bedCache"));
			bedListDirty = AccessTools.StaticFieldRefAccess<bool>(AccessTools.DeclaredField(utility, "bedCacheDirty"));

			var harmony = new Harmony("sammael.harmony3strictcompat");
			var bump = new HarmonyMethod(typeof(SboOwnedBedCache), nameof(Bump));
			var compMutators = new HashSet<string> { "ForceAddPawn", "ForceRemovePawn", "TryAssignPawn", "TryUnassignPawn", "SortAssignedPawns", "PostSpawnSetup", "PostDeSpawn", "PostSwapMap" };
			int hooked = 0;
			foreach (var type in typeof(CompAssignableToPawn).AllSubclasses().Prepend(typeof(CompAssignableToPawn)))
				foreach (var m in AccessTools.GetDeclaredMethods(type))
					if (compMutators.Contains(m.Name) && !m.IsAbstract && !m.ContainsGenericParameters && m.GetMethodBody() != null)
					{
						harmony.Patch(m, postfix: bump);
						hooked++;
					}
			foreach (var name in new[] { "ClaimBedIfNonMedical", "UnclaimBed", "UnclaimAll", "ClaimDeathrestCasket", "UnclaimDeathrestCasket", "Notify_ChangedGuestStatus" })
				if (AccessTools.DeclaredMethod(typeof(Pawn_Ownership), name) is { } m)
				{
					harmony.Patch(m, postfix: bump);
					hooked++;
				}
			harmony.Patch(AccessTools.Method(typeof(Verse.Profile.MemoryUtility), nameof(Verse.Profile.MemoryUtility.ClearAllMapsAndWorld)),
				postfix: new HarmonyMethod(typeof(SboOwnedBedCache), nameof(Reset)));
			harmony.Patch(allBeds,
				prefix: new HarmonyMethod(typeof(SboOwnedBedCache), nameof(LockBedList)), finalizer: new HarmonyMethod(typeof(SboOwnedBedCache), nameof(UnlockBedList)));
			harmony.Patch(getMain, prefix: new HarmonyMethod(typeof(SboOwnedBedCache), nameof(Lookup)),
				postfix: new HarmonyMethod(typeof(SboOwnedBedCache), nameof(Store)));
			Log.Message($"[Harmony3StrictCompat] Sensible Bed Ownership: OwnedBed cache on ({hooked} ownership methods watched)");
			// GetMainBed's fallback (no bed on the pawn's map) picks among all assigned beds with b.Map.IsPlayerHome and
			// b.Map.uniqueID, but an assigned bed can be on no map at all (gravship in flight, stored or minified), and
			// then it throws: "Exception while recalculating WantToSleepWithSpouseOrLover thought state", 10 a session.
			// The lambdas treat a bed with no map as not at home and as the last choice.
			if (Harmony3StrictCompatMod.Target("SensibleBedOwnership.Utility+<>c:<GetMainBed>b__16_0") is { } atHome)
				harmony.Patch(atHome, prefix: new HarmonyMethod(typeof(SboOwnedBedCache), nameof(NoMapNotHome)));
			foreach (var name in new[] { "<GetMainBed>b__16_1", "<GetMainBed>b__16_2" })
				if (Harmony3StrictCompatMod.Target("SensibleBedOwnership.Utility+<>c:" + name) is { } mapOrder)
					harmony.Patch(mapOrder, prefix: new HarmonyMethod(typeof(SboOwnedBedCache), nameof(NoMapLast)));
		}

		static bool NoMapNotHome(Building_Bed b, ref bool __result)
		{
			if (b?.Map != null) return true;
			__result = false;
			return false;
		}

		static bool NoMapLast(Building_Bed b, ref int __result)
		{
			if (b?.Map != null) return true;
			__result = int.MaxValue;
			return false;
		}

		static void Bump() => System.Threading.Interlocked.Increment(ref epoch);

		static void LockBedList(out bool __state)
		{
			__state = false;
			System.Threading.Monitor.Enter(bedListLock, ref __state);
		}

		static void UnlockBedList(bool __state)
		{
			if (__state) System.Threading.Monitor.Exit(bedListLock);
		}

		static void Reset()
		{
			cache.Clear();
			Bump();
		}

		static bool Lookup(Pawn pawn, ref Building_Bed __result, out bool __state)
		{
			__state = false;
			if (bypass || pawn == null || Current.Game == null) return true;
			__state = true;
			if (!cache.TryGetValue(pawn, out var e) || !Valid(pawn, e)) { misses++; return true; }
			if (++checks % 64 == 0 && !Verify(pawn, e.bed)) { misses++; return true; }
			hits++;
			__result = e.bed;
			__state = false;
			return false;
		}

		static void Store(Pawn pawn, Building_Bed __result, bool __state)
		{
			if (!__state) return;
			if (cache.Count > 4096) cache.Clear();
			cache[pawn] = new Entry
			{
				bed = __result, preferred = preferredBed(pawn), epoch = epoch, tick = Find.TickManager.TicksGame,
				map = pawn.MapHeld, bedList = bedListDirty() ? null : bedList(),
			};
			if (!reported && hits + misses >= 200000)
			{
				reported = true;
				Log.Message($"[Harmony3StrictCompat] Sensible Bed Ownership OwnedBed cache: {hits} hits, {misses} misses, {mismatches} mismatches in {checks / 64} spot checks");
			}
		}

		static bool Valid(Pawn pawn, Entry e)
		{
			int age = Find.TickManager.TicksGame - e.tick;
			return e.epoch == epoch && age >= 0 && age < 250 && e.bedList != null && !bedListDirty() && e.bedList == bedList()
				&& e.map == pawn.MapHeld && e.preferred == preferredBed(pawn)
				&& (e.bed == null || (e.bed.Spawned && e.bed.OwnersForReading.Contains(pawn)));
		}

		// Recompute through SBO (bypassing the cache) and compare with what the cache would have returned.
		static bool Verify(Pawn pawn, Building_Bed cached)
		{
			Building_Bed fresh;
			bypass = true;
			try { fresh = mainBed(pawn); }
			finally { bypass = false; }
			if (fresh == cached) return true;
			cache.TryRemove(pawn, out _);
			if (++mismatches == 1)
				Log.Warning($"[Harmony3StrictCompat] Sensible Bed Ownership OwnedBed cache was stale for {pawn.LabelShort}: cached {cached?.ThingID ?? "no bed"}, " +
					$"SBO now says {fresh?.ThingID ?? "no bed"}. Something changed bed ownership without a watched method; entry dropped. Please report what just happened.");
			return false;
		}
	}

	// ---- "Do until you have X" bills: count the products once per bill every 600 ticks -----------------------
	// Personal tweak, not a fix. Every time a pawn looks for work at a bench, Bill_Production.ShouldDoNow counts the
	// bill's products: every item of that def on the map for armor and weapons, and Better Workbench Management's
	// postfix adds every colonist's gear ("count equipped"), caravans ("count away") and its extra product filter on
	// top. Circinus 2026-11-20, 29 colonists: 0.45 counts a tick, 87 us each in BWM's postfix alone, 2.7% of frame
	// with Hauler's Dream's postfix and Compositable Loadouts' ShouldDoNow prefix. The answer only matters when it
	// crosses the bill's target, which is rare.
	// The count call inside ShouldDoNow goes through a per-bill cache: one real count (vanilla plus every mod's
	// patches, whatever they are), reused for 600 ticks. Finishing an iteration of any bill drops the entries for
	// that product, so a bill sees a freshly made item at once and nothing is overcrafted because of the cache.
	// What is late by up to 600 ticks: a bill restarting after its product was destroyed, sold, or taken off the
	// map, and a change of the bill's own count options. Bills that count through BWM's extra product filter can
	// make one item too many when a different bill made the counted item. The bill row ("3/5") and the unpause
	// check do not go through ShouldDoNow and stay live. A one-time line reports hits/misses.
	// Loadout Compositing's per-tag bills never reach that call: its ShouldDoNow prefix answers for them through
	// BillUtility.Satisfied, which counts on its own (sampling profile 2026-11-22: 1.8 s of a 91 s tick, all of it
	// the real count). The same call swap in Satisfied sends them through the same cache, with the same lateness;
	// the prefix is Satisfied's only caller. The report line counts those lookups apart.
	// Applied from the mod constructor like the other game-method fixes, not from a static constructor: read at
	// [StaticConstructorOnStartup] time (after other mods patched ShouldDoNow) the fingerprint came out as
	// 0xACA7CD6390EDB9E3 instead of the DLL's 0x91426C66CA668FA7 (2026-11-20; why is not established).
	static class BillCountCache
	{
		const int MaxAgeTicks = 600;

		struct Entry
		{
			public int count, tick;
			public ThingDef product;
		}

		static readonly System.Collections.Concurrent.ConcurrentDictionary<Bill_Production, Entry> cache = new();
		static int hits, misses, perTag;
		static bool reported;

		internal static void Init(Harmony harmony)
		{
			var shouldDoNow = Harmony3StrictCompatMod.Target("RimWorld.Bill_Production:ShouldDoNow");
			if (shouldDoNow == null) return;
			harmony.Patch(shouldDoNow, transpiler: new HarmonyMethod(typeof(BillCountCache), nameof(UseCache)));
			if (Harmony3StrictCompatMod.Target("Inventory.BillUtility:Satisfied") is { } satisfied)
			{
				harmony.Patch(satisfied, transpiler: new HarmonyMethod(typeof(BillCountCache), nameof(UseCache)),
					postfix: new HarmonyMethod(typeof(BillCountCache), nameof(ProbePerTagWanted)));
				pawnsFor = AccessTools.Method("Inventory.LoadoutManager:PawnsFor");
				desiredTarget = AccessTools.Method("Inventory.BillUtility:DesiredTargetCount");
			}
			harmony.Patch(AccessTools.Method(typeof(Bill_Production), nameof(Bill_Production.Notify_IterationCompleted)),
				postfix: new HarmonyMethod(typeof(BillCountCache), nameof(ProductMade)));
			if (Harmony3StrictCompatMod.Target("Verse.Pawn:SpawnSetup") is { } spawnSetup)
				harmony.Patch(spawnSetup, postfix: new HarmonyMethod(typeof(BillCountCache), nameof(ColonistArrived)));
			harmony.Patch(AccessTools.Method(typeof(MemoryUtility), nameof(MemoryUtility.ClearAllMapsAndWorld)),
				postfix: new HarmonyMethod(typeof(BillCountCache), nameof(Reset)));
		}

		static IEnumerable<CodeInstruction> UseCache(IEnumerable<CodeInstruction> instructions, MethodBase original)
		{
			var codes = instructions.ToList();
			var live = AccessTools.Method(typeof(RecipeWorkerCounter), nameof(RecipeWorkerCounter.CountProducts));
			var calls = codes.Where(c => c.Calls(live)).ToList();
			if (calls.Count != 1)
			{
				Log.Error($"[Harmony3StrictCompat] {original.DeclaringType?.Name}.{original.Name} counts products {calls.Count} times instead of once, bill count cache not applied");
				return codes;
			}
			calls[0].opcode = OpCodes.Call;
			calls[0].operand = AccessTools.Method(typeof(BillCountCache),
				original.DeclaringType == typeof(Bill_Production) ? nameof(Count) : nameof(CountPerTag));
			return codes;
		}

		static int CountPerTag(RecipeWorkerCounter counter, Bill_Production bill)
		{
			perTag++;
			return Count(counter, bill);
		}

		// Same stack shape as the call it replaces: (counter, bill) -> count.
		static int Count(RecipeWorkerCounter counter, Bill_Production bill)
		{
			int now = Find.TickManager.TicksGame;
			if (cache.TryGetValue(bill, out var e) && (uint)(now - e.tick) < MaxAgeTicks)
			{
				hits++;
				return e.count;
			}
			misses++;
			int count = counter.CountProducts(bill);
			if (cache.Count > 4096) cache.Clear();
			cache[bill] = new Entry { count = count, tick = now, product = ProductOf(bill) };
			if (!reported && hits + misses >= 5000)
			{
				reported = true;
				Log.Message($"[Harmony3StrictCompat] Bill count cache: {hits} hits, {misses} real counts, {cache.Count} bills, {perTag} lookups from Loadout Compositing per-tag bills");
			}
			return count;
		}

		static ThingDef ProductOf(Bill_Production bill) => bill.recipe?.products is { Count: > 0 } p ? p[0].thingDef : null;

		static void ProductMade(Bill_Production __instance)
		{
			var product = ProductOf(__instance);
			foreach (var kv in cache)
				if (product == null || kv.Value.product == product)
					cache.TryRemove(kv.Key, out _);
			ProbePerTagMade(__instance);
		}

		static void Reset() => cache.Clear();

		// A colonist (or colony mech) arriving on a map changes what the bills there should count: a gravship crew or
		// a caravan back home brings its worn gear, and a Loadout Compositing per-tag bill's target grows with every
		// tagged pawn on the map at once. Every cached count is dropped so the next look counts live; without this a
		// count up to 600 ticks old could start a craft the returning pawns' own gear already covers (2026-11-23).
		static void ColonistArrived(Pawn __instance, bool respawningAfterLoad)
		{
			if (respawningAfterLoad || cache.IsEmpty || __instance.Faction is not { IsPlayer: true }) return;
			if (!__instance.IsColonist && !__instance.IsColonyMech) return;
			cache.Clear();
		}

		// ---- TEMPORARY probe (2026-11-23): per-tag bills overcrafted by 2-3 after a gravship trip ------------------
		// Logs, for a Loadout Compositing per-tag bill, every time it decides to craft (Satisfied false) with numbers
		// that differ from its last line, and every finished craft: the target, the count the bill used (through the
		// cache), the live count, and the tagged pawns on the bill's map. Remove (source, README row, About bullet)
		// once the overcraft is explained.
		static MethodInfo pawnsFor, desiredTarget;
		static readonly Dictionary<Bill_Production, string> probeLast = new();

		internal static bool IsPerTag(Bill_Production bill) => bill.repeatMode?.defName == "W_PerTag";

		static string ProbeState(Bill_Production bill)
		{
			int target = desiredTarget != null ? (int)desiredTarget.Invoke(null, [bill]) : -1;
			int live = bill.recipe.WorkerCounter.CountProducts(bill);
			string cached = cache.TryGetValue(bill, out var e) ? $"{e.count} ({Find.TickManager.TicksGame - e.tick} ticks old)" : "none";
			var pawns = pawnsFor?.Invoke(null, [bill]) is IEnumerable<Pawn> ps ? string.Join(", ", ps.Select(p => p.LabelShort)) : "?";
			return $"target {target}, cached count {cached}, live count {live}, tagged pawns on map [{pawns}]";
		}

		static readonly Dictionary<Bill_Production, int> probeTick = new();

		static void ProbePerTagWanted(Bill_Production productionBill, bool __result)
		{
			if (__result || productionBill.suspended || !IsPerTag(productionBill) || !UnityData.IsInMainThread) return;
			int now = Find.TickManager.TicksGame;
			if (probeTick.TryGetValue(productionBill, out int at) && (uint)(now - at) < 250) return; // the live count is the expensive part
			probeTick[productionBill] = now;
			string state = ProbeState(productionBill);
			if (probeLast.TryGetValue(productionBill, out var last) && last == state) return;
			probeLast[productionBill] = state;
			Log.Message($"[Harmony3StrictCompat] per-tag bill probe: {productionBill.recipe.defName} at {productionBill.billStack?.billGiver} wants to craft: {state}");
		}

		static void ProbePerTagMade(Bill_Production bill)
		{
			if (!IsPerTag(bill)) return;
			probeLast.Remove(bill);
			Log.Message($"[Harmony3StrictCompat] per-tag bill probe: {bill.recipe.defName} at {bill.billStack?.billGiver} finished one: {ProbeState(bill)}");
		}
	}

	// ---- Ideology ancient complex mission: colonist count up to the whole colony -----------------------------
	// The relic hunt's "supply exactly N colonists" mission rolls N = Rand.Range(min, population): min is 3..8 by
	// threat points, population counts the home map's adult, healthy, non-slave free colonists (pawns away in
	// outposts or caravans are already left out). So it can ask for every fighter but one: 23 of 24 on 2026-11-29.
	// Royalty's bandit camp mission, the other "send N colonists" mission, stops at half the population.
	// Prefix: TryGetRequiredColonistCount gets a smaller population, so the roll becomes min..max(min, population/2),
	// the bandit camp rule. A population at or below min is left alone, so the "too few colonists" refusal is
	// unchanged. The site's threat points scale with N, so a smaller team also meets a smaller defence.
	static class AncientComplexMissionHalfColony
	{
		static FieldInfo minCurveField;
		static SimpleCurve minCurve;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("RimWorld.QuestGen.QuestNode_Root_Mission_AncientComplex:TryGetRequiredColonistCount") is not { } count) return;
			// FieldInfo only: GetValue here would run the quest node's static constructor at startup.
			minCurveField = AccessTools.Field(count.DeclaringType, "MinFreeColonistsOverPointsCurve");
			if (minCurveField?.FieldType != typeof(SimpleCurve))
			{
				Log.Error("[Harmony3StrictCompat] QuestNode_Root_Mission_AncientComplex.MinFreeColonistsOverPointsCurve is gone: the game updated, remove or redo the ancient complex mission colonist cap");
				return;
			}
			harmony.Patch(count, prefix: new HarmonyMethod(typeof(AncientComplexMissionHalfColony), nameof(HalfPopulation)));
		}

		static void HalfPopulation(float points, ref int population)
		{
			minCurve ??= (SimpleCurve)minCurveField.GetValue(null);
			int min = (int)minCurve.Evaluate(points);
			if (population > min)
				population = Math.Max(min + 1, population / 2 + 1);  // Rand.Range's upper bound is exclusive
		}
	}

	// ---- Vanilla Gravship Expanded - Chapter 2: warcomputer search for every player turret ---------------------
	// Its Building_TurretGun.Tick postfix calls WarcomputerHelper.ApplyForcedMissRadiusBuffs for every player
	// turret once every 250 ticks. The method first walks the colony's building list for an active warcomputer and
	// only then looks at the turret: the answer is used for the gauss gun and the gauss howitzer and for nothing
	// else. Sampling profile 2026-11-22: 1.1 s of 5.1 s turret tick time in 3 minutes; 0 s in the next session
	// with this prefix.
	// Prefix: every other turret skips the call, which for it did nothing but compute the unused answer. The two
	// gauss turrets run the original unchanged. A one-time line reports how many calls were skipped.
	static class VgeWarcomputerOnlyForGaussGuns
	{
		static FieldInfo gunField, howitzerField;
		static ThingDef gun, howitzer;
		static bool resolved, reported;
		static int calls, skipped;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("VanillaGravshipExpanded2.WarcomputerHelper:ApplyForcedMissRadiusBuffs") is not { } apply) return;
			var defOf = AccessTools.TypeByName("VanillaGravshipExpanded2.InternalDefOf");
			gunField = defOf == null ? null : AccessTools.Field(defOf, "VGE_GaussGun");
			howitzerField = defOf == null ? null : AccessTools.Field(defOf, "VGE_GaussHowitzer");
			if (gunField == null || howitzerField == null)
			{
				Log.Error("[Harmony3StrictCompat] VanillaGravshipExpanded2.InternalDefOf no longer has VGE_GaussGun and VGE_GaussHowitzer: its mod updated, remove or redo this fix");
				return;
			}
			harmony.Patch(apply, prefix: new HarmonyMethod(typeof(VgeWarcomputerOnlyForGaussGuns), nameof(OnlyGaussGuns)));
		}

		static bool OnlyGaussGuns(Building_TurretGun turret)
		{
			if (!resolved)
			{
				// The mod's own def fields, the same objects the original compares against. Filled long before
				// the first turret ticks.
				gun = (ThingDef)gunField.GetValue(null);
				howitzer = (ThingDef)howitzerField.GetValue(null);
				resolved = true;
			}
			var def = turret?.def;
			bool run = def == null || def == gun || def == howitzer;
			calls++;
			if (!run) skipped++;
			if (!reported && calls >= 2000)
			{
				reported = true;
				Log.Message($"[Harmony3StrictCompat] Warcomputer check: skipped for {skipped} of {calls} turret calls (only gauss turrets use it)");
			}
			return run;
		}
	}

	// ---- Quiet Wonders: sleep dim reads the room type of every awake pawn's room -------------------------------
	// QWLife.FindAsleepRooms (setting sleepDim, every 60 ticks) reads room.Role for the room of every humanlike
	// pawn on the map, awake or asleep. Role on a dirty room runs Room.UpdateRoomStatsAndRole, and after a fight
	// the cleanup keeps rooms dirty. Sampling profile 2026-11-24 (262 pawns, hive cleanup): 1.0 s of 28 s main
	// thread, 4% of every frame, almost all of it in that stat update.
	// Prefix with the same result: awake pawns only feed awakeIds, and awakeIds is only subtracted from sleepIds,
	// which holds bedrooms and barracks only. So an awake pawn adds its room ID without the room checks; a pawn
	// asleep in bed still gets the full check. A one-time line reports how many room checks were left out.
	static class QuietWondersSleepDimRooms
	{
		static FieldInfo asleepField, awakeField, sleepField, roomRefField;
		static HashSet<int> asleepRooms, awakeIds, sleepIds;
		static Dictionary<int, Room> roomRef;
		static Func<bool> floorsOn;
		static Func<Thing, int> floorOf;
		static int scans, checks, pawnsSeen;
		static bool reported;

		// Only FieldInfos here: reading QWLife's static fields runs its static constructor, which creates
		// Materials and throws this early in startup (and then breaks QWLife for the whole session).
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("QuietWonders.QWLife:FindAsleepRooms") is not { } find) return;
			var life = find.DeclaringType;
			asleepField = AccessTools.Field(life, "asleepRooms");
			awakeField = AccessTools.Field(life, "awakeIds");
			sleepField = AccessTools.Field(life, "sleepIds");
			roomRefField = AccessTools.Field(life, "roomRef");
			var floors = AccessTools.TypeByName("QuietWonders.QWLogicalFloors");
			var on = floors == null ? null : AccessTools.PropertyGetter(floors, "On");
			var of = floors == null ? null : AccessTools.Method(floors, "FloorOf", [typeof(Thing)]);
			if (asleepField?.FieldType != typeof(HashSet<int>) || awakeField?.FieldType != typeof(HashSet<int>)
				|| sleepField?.FieldType != typeof(HashSet<int>) || roomRefField?.FieldType != typeof(Dictionary<int, Room>) || on == null || of == null)
			{
				Log.Error("[Harmony3StrictCompat] Quiet Wonders QWLife room sets or QWLogicalFloors.On/FloorOf no longer exist: its mod updated, remove or redo this fix");
				return;
			}
			floorsOn = AccessTools.MethodDelegate<Func<bool>>(on);
			floorOf = AccessTools.MethodDelegate<Func<Thing, int>>(of);
			harmony.Patch(find, prefix: new HarmonyMethod(typeof(QuietWondersSleepDimRooms), nameof(FindAsleepRooms)));
		}

		// Same steps as the original, in the same order, except that the room checks run for sleepers only.
		static bool FindAsleepRooms(Map map)
		{
			if (roomRef == null)
			{
				// QWLife is initialized by now: this runs inside a call to its own static method.
				asleepRooms = (HashSet<int>)asleepField.GetValue(null);
				awakeIds = (HashSet<int>)awakeField.GetValue(null);
				sleepIds = (HashSet<int>)sleepField.GetValue(null);
				roomRef = (Dictionary<int, Room>)roomRefField.GetValue(null);
			}
			asleepRooms.Clear();
			awakeIds.Clear();
			sleepIds.Clear();
			var pawns = map.mapPawns.AllPawnsSpawned;
			for (int i = 0; i < pawns.Count; i++)
			{
				var pawn = pawns[i];
				if (!pawn.RaceProps.Humanlike || (floorsOn() && floorOf(pawn) != 0)) continue;
				pawnsSeen++;
				var room = RegionAndRoomQuery.GetRoom(pawn, RegionType.Set_All);
				if (room == null) continue;
				if (RestUtility.Awake(pawn) || !RestUtility.InBed(pawn))
				{
					awakeIds.Add(room.ID);
					continue;
				}
				checks++;
				if (!room.PsychologicallyOutdoors && (room.Role == RoomRoleDefOf.Bedroom || room.Role == RoomRoleDefOf.Barracks))
				{
					sleepIds.Add(room.ID);
					roomRef[room.ID] = room;
				}
			}
			foreach (int id in sleepIds)
				if (!awakeIds.Contains(id)) asleepRooms.Add(id);
			if (!reported && ++scans >= 300)
			{
				reported = true;
				Log.Message($"[Harmony3StrictCompat] Quiet Wonders sleep dim: {scans} scans checked the room type for {checks} sleeping pawns instead of all {pawnsSeen} humanlike pawns");
			}
			return false;
		}
	}

	// ---- Per-tick stat reads: scanner operation, skill learning, biosculpter pods --------------------------------
	// Sampling profile 2026-12-09 (281 pawns, speed 2): four call sites compute a full stat on every tick.
	// JobDriver_OperateScanner learns Intellectual each tick, which reads GlobalLearningFactor through Vanilla
	// Skills Expanded's LearnRateFactor_Prefix (every other per-tick Learn call goes the same way), and
	// CompScanner.Used reads the operator's scan speed stat; CompBiosculpterPod reads the pod speed stat and the
	// occupant speed stat for every occupied pod. None of these stats is marked cacheable, so the game's own
	// cacheStaleAfterTicks argument does nothing for them.
	// Transpiler: those GetStatValue calls go through Get below, which keeps the value per thing and stat for 60
	// ticks. A change to the stat (new hediff, dirtier room, inspiration) reaches these readers up to one game
	// second late; every other reader of the stat is untouched. One-time line with the share of reads saved.
	static class StaleStatReads
	{
		const int StaleTicks = 60;
		[ThreadStatic] static Dictionary<(Thing, StatDef), (float value, int tick)> cache;
		static int reads, real;
		static bool reported;

		internal static void Init(Harmony harmony)
		{
			var transpiler = new HarmonyMethod(typeof(StaleStatReads), nameof(Transpile));
			foreach (var name in new[]
			{
				"VSE.Passions.PassionPatches:LearnRateFactor_Prefix",
				"RimWorld.CompScanner:Used",
				"RimWorld.CompBiosculpterPod:get_CleanlinessSpeedFactor",
				"RimWorld.CompBiosculpterPod:GetCycleSpeedFactorForPawn",
			})
				if (Harmony3StrictCompatMod.Target(name) is { } method)
					harmony.Patch(method, transpiler: transpiler);
		}

		static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions, MethodBase original)
		{
			var read = AccessTools.Method(typeof(StatExtension), nameof(StatExtension.GetStatValue));
			var mine = AccessTools.Method(typeof(StaleStatReads), nameof(Get));
			int found = 0;
			foreach (var ins in instructions)
			{
				if (ins.Calls(read))
				{
					ins.operand = mine;
					found++;
				}
				yield return ins;
			}
			if (found == 0)
				Log.Error($"[Harmony3StrictCompat] {original.DeclaringType?.Name}.{original.Name} no longer calls GetStatValue: its mod updated, remove or redo this fix");
		}

		static float Get(Thing thing, StatDef stat, bool applyPostProcess, int cacheStaleAfterTicks)
		{
			cache ??= new Dictionary<(Thing, StatDef), (float value, int tick)>();
			int now = Find.TickManager.TicksGame;
			reads++;
			// Unsigned compare: an entry from a later tick (another save loaded) counts as stale.
			if (cache.TryGetValue((thing, stat), out var entry) && (uint)(now - entry.tick) < StaleTicks) return entry.value;
			real++;
			// ponytail: whole-table clear instead of pruning dead things; fine while a few dozen things use it.
			if (cache.Count > 2048) cache.Clear();
			float value = thing.GetStatValue(stat, applyPostProcess, cacheStaleAfterTicks);
			cache[(thing, stat)] = (value, now);
			if (!reported && reads >= 20000)
			{
				reported = true;
				Log.Message($"[Harmony3StrictCompat] Per-tick stat reads: {reads} reads by scanner, skill learning and biosculpter code, {real} computed, the rest reused for up to {StaleTicks} ticks");
			}
			return value;
		}
	}

	// ---- Vanilla: a bench with many bills runs many whole-map ingredient searches in one work turn ---------------
	// WorkGiver_DoBill.StartOrResumeBillJob walks the bench's bills in order. A bill whose ingredient search
	// fails is retried 500-600 ticks later, and a failed search walks every region of the map. A bench with many
	// bills that rarely have ingredients (two smelters with 35 "smelt apparel / weapon / destroy" bills here) has
	// several of them due on the same visit, all searched in one pawn's turn. Reach probe 2026-12-09: 3.8-4.9 ms
	// per smelter visit, and single job searches of 10-25 ms are what is left of the visible stutter at speed 1.
	// Personal tweak: at most two failed ingredient searches per bench visit. Further bills due on that visit
	// are answered "nothing found" without a search, and their retry tick is put back afterwards, so they are
	// first in line on the next visit (a bench with due bills is visited every few seconds). The same searches
	// run, spread over more ticks; a bill low in a long list can start a few visits later. Right-click orders,
	// forced jobs and medical bills are not capped. A one-time line reports how many searches were moved.
	static class BillIngredientSearchCap
	{
		const int MaxFailedPerVisit = 2;
		[ThreadStatic] static bool inVisit;
		[ThreadStatic] static int failed;
		[ThreadStatic] static List<(Bill bill, int retryTick)> moved;
		static int visits, searched, movedTotal;
		static bool reported;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("RimWorld.WorkGiver_DoBill:StartOrResumeBillJob") is not { } visit
				|| Harmony3StrictCompatMod.Target("RimWorld.WorkGiver_DoBill:TryFindBestBillIngredients") is not { } search) return;
			var me = typeof(BillIngredientSearchCap);
			harmony.Patch(visit, prefix: new HarmonyMethod(me, nameof(VisitStart)), finalizer: new HarmonyMethod(me, nameof(VisitEnd)));
			// First: a mod that replaces the search in its own prefix must not run it for a capped bill.
			harmony.Patch(search, prefix: new HarmonyMethod(me, nameof(Search)) { priority = Priority.First },
				postfix: new HarmonyMethod(me, nameof(SearchDone)));
		}

		static void VisitStart(Pawn __0, bool __2, out bool __state)
		{
			__state = !inVisit && !__2 && FloatMenuMakerMap.makingFor != __0;
			if (!__state) return;
			inVisit = true;
			failed = 0;
		}

		static void VisitEnd(bool __state)
		{
			if (!__state) return;
			inVisit = false;
			// The game has just given each capped bill a 500-600 tick wait as if its search had failed.
			if (moved != null && moved.Count > 0)
			{
				foreach (var (bill, retryTick) in moved) bill.nextTickToSearchForIngredients = retryTick;
				movedTotal += moved.Count;
				moved.Clear();
			}
			if (!reported && ++visits >= 300)
			{
				reported = true;
				Log.Message($"[Harmony3StrictCompat] Bill ingredient search cap: {visits} bench visits ran {searched} ingredient searches and left {movedTotal} for the next visit");
			}
		}

		static bool Search(Bill __0, ref bool __result, out bool __state)
		{
			__state = !inVisit || failed < MaxFailedPerVisit || __0 is Bill_Medical;
			if (__state) return true;
			(moved ??= new List<(Bill, int)>()).Add((__0, __0.nextTickToSearchForIngredients));
			__result = false;
			return false;
		}

		static void SearchDone(bool __result, bool __state)
		{
			if (!inVisit || !__state) return;
			searched++;
			if (!__result) failed++;
		}
	}

	// ---- Vanilla: new terrain built before the old floor is out ----------------------------------------------------
	// A terrain blueprint on a floored cell first gets a "remove floor" job (WorkGiver_ConstructDeliverResources.
	// RemoveExistingFloorJob). When this pawn cannot take it (another pawn has reserved the floor cell, or the
	// "remove floors" work type is disabled for it; [FSF] Complex Jobs moves that work giver to its own work type),
	// JobOnThing goes on to deliver resources anyway. The blueprint becomes a frame, and frame work never looks at
	// the floor again. Two results, both silent:
	// - a foundation (Vanilla Gravship Expanded lets subarmor be drawn over substructure): Frame.CompleteConstruction
	//   has destroyed the frame and its materials when TerrainGrid.SetFoundation refuses with "Tried to set foundation
	//   ... but there is an under terrain there". The tile stays as it was (60+ subarmor tiles on 2026-12-13).
	// - a plain floor: the pawn still walking to its remove-floor job (it targets the cell and ignores designations)
	//   arrives after the new floor is laid and strips that one. Read from the code, not seen in a probe.
	// Fix 1: no delivery and no frame for a terrain blueprint whose floor still has to come out; the blueprint
	// waits for a pawn that removes the floor. Fix 2, for frames that already stand and for mods that deliver
	// their own way: when a foundation frame is completed over a floor, the floor is removed first, with its
	// materials dropped as for a remove-floor job. The first five skipped deliveries are logged with the reason.
	static class OldFloorOutBeforeNewTerrain
	{
		static int held, cleared;

		internal static void Init(Harmony harmony)
		{
			var me = typeof(OldFloorOutBeforeNewTerrain);
			if (Harmony3StrictCompatMod.Target("RimWorld.WorkGiver_ConstructDeliverResourcesToBlueprints:JobOnThing") is { } deliver)
				harmony.Patch(deliver, postfix: new HarmonyMethod(me, nameof(NoDeliveryOverOldFloor)) { priority = Priority.Last });
			// This giver answers "has a job" from its own copy of the tests, so it must give the same answer, or the
			// game logs "provided target ... but yielded no actual job" (seen on the first launch, 2026-12-13).
			if (Harmony3StrictCompatMod.Target("RimWorld.WorkGiver_ConstructDeliverResourcesToBlueprints:HasJobOnThing") is { } has)
				harmony.Patch(has, postfix: new HarmonyMethod(me, nameof(SameAnswerAsJob)) { priority = Priority.Last });
			if (Harmony3StrictCompatMod.Target("RimWorld.Frame:CompleteConstruction") is { } complete)
				harmony.Patch(complete, prefix: new HarmonyMethod(me, nameof(FloorOutUnderFoundation)));
		}

		static void NoDeliveryOverOldFloor(Pawn __0, Thing __1, ref Job __result)
		{
			if (__result == null || (__result.def != JobDefOf.HaulToContainer && __result.def != JobDefOf.PlaceNoCostFrame)) return;
			if (__1 is not Blueprint blue || blue.def.entityDefToBuild is not TerrainDef || !blue.Spawned
				|| !blue.Map.terrainGrid.CanRemoveTopLayerAt(blue.Position)) return;
			__result = null;
			if (++held > 5 && held != 500) return;
			if (held == 500)
			{
				Log.Message("[Harmony3StrictCompat] Old floor first: 500 deliveries to terrain blueprints held back until their old floor was removed");
				return;
			}
			var type = WorkGiverDefOf.ConstructRemoveFloors.workType;
			string why = __0.WorkTypeIsDisabled(type)
				? $"work type {type.defName} is disabled for it"
				: $"the floor cell is reserved by {__0.Map.reservationManager.FirstRespectedReserver(blue.Position, __0, ReservationLayerDefOf.Floor)?.LabelShort ?? "nobody (other reason)"}";
			Log.Message($"[Harmony3StrictCompat] Old floor first: {__0.LabelShort} ({__0.def.defName}) gets no delivery to {blue.def.entityDefToBuild.defName} at {blue.Position} while {blue.Map.terrainGrid.TopTerrainAt(blue.Position).defName} is still there: {why}");
		}

		static void SameAnswerAsJob(WorkGiver_Scanner __instance, Pawn __0, Thing __1, bool __2, ref bool __result)
		{
			if (!__result || __1 is not Blueprint blue || blue.def.entityDefToBuild is not TerrainDef || !blue.Spawned
				|| !blue.Map.terrainGrid.CanRemoveTopLayerAt(blue.Position)) return;
			// The pawn that can take the remove-floor job itself keeps the game's answer.
			if (__0.CanReserve(blue.Position, 1, -1, ReservationLayerDefOf.Floor)
				&& !__0.WorkTypeIsDisabled(WorkGiverDefOf.ConstructRemoveFloors.workType)) return;
			__result = __instance.JobOnThing(__0, __1, __2) != null;
		}

		static bool FloorOutUnderFoundation(Frame __instance)
		{
			if (__instance.def.entityDefToBuild is not TerrainDef { isFoundation: true } || !__instance.Spawned) return true;
			var grid = __instance.Map.terrainGrid;
			var c = __instance.Position;
			// Temporary terrain is handled by SetFoundation itself; a floor that cannot be removed keeps the game's error.
			if (grid.UnderTerrainAt(c) == null || grid.TempTerrainAt(c) != null || !grid.CanRemoveTopLayerAt(c)) return true;
			var floor = grid.TopTerrainAt(c);
			grid.RemoveTopLayer(c);
			if (++cleared == 1 || cleared == 100)
				Log.Message($"[Harmony3StrictCompat] Old floor first: {cleared} foundation frame(s) completed over a floor, floor removed first (latest: {floor.defName} under {__instance.def.entityDefToBuild.defName} at {c})");
			// The terrain change cancels a frame that can no longer stand there; then there is nothing to complete.
			return !__instance.Destroyed;
		}
	}

	// ---- Satellite Minimap: texture colour cache empties itself on a big map --------------------------------------
	// Feed.AvgOf gives the average colour of a thing's texture: a GPU blit to an 8x8 render texture and a
	// synchronous read back (1.5-12 ms each on 1.7), kept in a table by texture. The table is cleared whenever it
	// reaches 512 textures. This colony shows more textures than that, so the rolling re-bake of the map picture
	// keeps reading textures back: sampling profile 2026-12-09, at least 559 read backs in 30 s, 0.78 ms per
	// frame on average and single frames 3-12 ms longer, although the mod budgets 0.15 ms per bake slice.
	// Transpiler: the limit becomes 65,536 textures (about 1.5 MB at most). Each texture is then read once.
	static class SatelliteMinimapKeepsTextureColours
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("SatelliteMinimap.Feed:AvgOf") is { } avg)
				harmony.Patch(avg, transpiler: new HarmonyMethod(typeof(SatelliteMinimapKeepsTextureColours), nameof(Transpile)));
		}

		static IEnumerable<CodeInstruction> Transpile(IEnumerable<CodeInstruction> instructions)
		{
			int found = 0;
			foreach (var ins in instructions)
			{
				if (ins.opcode == OpCodes.Ldc_I4 && ins.operand is int limit && limit == 512)
				{
					ins.operand = 65536;
					found++;
				}
				yield return ins;
			}
			if (found != 1)
				Log.Error($"[Harmony3StrictCompat] Satellite Minimap Feed.AvgOf: expected 1 cache limit of 512, found {found}: its mod updated, remove or redo this fix");
		}
	}

	// ---- Vanilla Gravship Expanded: selecting a minified gravship capacitor throws --------------------------------
	// CompVariableEfficiencyBattery fills its affectedBy field (the facilities comp) only in PostSpawnSetup.
	// The building inside a MinifiedThing is never spawned, so the field is null there and Efficiency throws a
	// NullReferenceException; the inspect pane shows "GetInspectString exception on MinifiedThing..." instead of
	// the capacitor's text (seen 2026-12-09 on a minified gravship capacitor).
	// Prefix on get_Efficiency: fill the field the same way PostSpawnSetup does when it is still null. With no
	// linked facility the original then answers the def's own efficiency.
	static class VgeMinifiedCapacitorInspect
	{
		static AccessTools.FieldRef<object, CompAffectedByFacilities> affectedBy;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("VanillaGravshipExpanded.CompVariableEfficiencyBattery:get_Efficiency") is not { } efficiency) return;
			// Fingerprint only: the prefix does what this does for a spawned building.
			Harmony3StrictCompatMod.Target("VanillaGravshipExpanded.CompVariableEfficiencyBattery:PostSpawnSetup");
			var field = AccessTools.Field(efficiency.DeclaringType, "affectedBy");
			if (field?.FieldType != typeof(CompAffectedByFacilities))
			{
				Log.Error("[Harmony3StrictCompat] Vanilla Gravship Expanded CompVariableEfficiencyBattery.affectedBy is gone: its mod updated, remove or redo this fix");
				return;
			}
			affectedBy = AccessTools.FieldRefAccess<object, CompAffectedByFacilities>(field);
			harmony.Patch(efficiency, prefix: new HarmonyMethod(typeof(VgeMinifiedCapacitorInspect), nameof(FillFacilities)));
		}

		static void FillFacilities(ThingComp __instance)
		{
			if (affectedBy(__instance) == null) affectedBy(__instance) = __instance.parent.GetComp<CompAffectedByFacilities>();
		}
	}

	// ---- Vanilla Temperature Expanded: selecting a minified AC control unit throws --------------------------------
	// CompResourceSingleton.CompInspectStringExtra reads AcPipeNet.ControllerList or AcPipeNet.Efficiency. The
	// building inside a MinifiedThing is not spawned and has no pipe net, so AcPipeNet is null and the inspect pane
	// shows "GetInspectString exception on MinifiedThing..." (seen 2026-12-09 while a pawn carried one).
	// Prefix: an unspawned unit has no network text to show, so it returns an empty string.
	static class VteMinifiedControlUnitInspect
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("VanillaTemperatureExpanded.Comps.CompResourceSingleton:CompInspectStringExtra") is { } inspect)
				harmony.Patch(inspect, prefix: new HarmonyMethod(typeof(VteMinifiedControlUnitInspect), nameof(Unspawned)));
		}

		static bool Unspawned(ThingComp __instance, ref string __result)
		{
			if (__instance.parent.Spawned) return true;
			__result = "";
			return false;
		}
	}

	// ---- Vanilla Temperature Expanded: ceiling fans stop spinning for good -----------------------------------------
	// CompCeilingFan.CompTick adds spinRate (0.5 idle, 10 at full power) to Building_CeilingFan.angle every tick and
	// never wraps it; the float is saved. At 2^23 degrees +0.5 rounds away, at 2^28 degrees +10 does: the fan is drawn at
	// a fixed angle forever although it shows "Power consumption: High" and still cools (2026-12-11 save: 19 of 30 fans
	// at exactly 268435456 or 8388608). Postfix wraps the angle to [0, 360); saved stuck values unstick on the next tick.
	static class VteCeilingFanAngleWrap
	{
		static FieldInfo angle;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("VanillaTemperatureExpanded.Comps.CompCeilingFan:CompTick") is not { } tick) return;
			angle = AccessTools.Field(AccessTools.TypeByName("VanillaTemperatureExpanded.Buildings.Building_CeilingFan"), "angle");
			if (angle == null)
			{
				Log.Error("[Harmony3StrictCompat] Building_CeilingFan.angle renamed: its mod updated, VTE ceiling fan fix skipped");
				return;
			}
			harmony.Patch(tick, postfix: new HarmonyMethod(typeof(VteCeilingFanAngleWrap), nameof(Wrap)));
		}

		static void Wrap(ThingComp __instance)
		{
			var fan = __instance.parent;
			if (!angle.DeclaringType.IsInstanceOfType(fan)) return;
			float a = (float)angle.GetValue(fan);
			if (a >= 360f) angle.SetValue(fan, a % 360f);
		}
	}

	// ---- UI Rethemed - Plants: "In the light" on cave plants that light does not hurt ----------------------------------
	// PlantHere.Cells counts a lit cell as exposed when the crop is cavePlant or diesToLight. The game only damages a
	// plant in light when diesToLight is set (Plant.DyingBecauseExposedToLight); Biomes! Caverns' dulcis and others are
	// cavePlant only and grow at full speed under a lamp. The false warning also marks the crop as one that won't grow
	// and hides every later check (cold, temperature). Transpiler: the cavePlant read becomes a diesToLight read.
	static class UirPlantsCavePlantInLight
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("UIRethemed.Plants.PlantHere:Cells", args: Type.EmptyTypes) is not { } cells) return;
			harmony.Patch(cells, transpiler: new HarmonyMethod(typeof(UirPlantsCavePlantInLight), nameof(OnlyDiesToLight)));
		}

		static IEnumerable<CodeInstruction> OnlyDiesToLight(IEnumerable<CodeInstruction> instructions)
		{
			var codes = instructions.ToList();
			var cavePlant = AccessTools.Field(typeof(PlantProperties), nameof(PlantProperties.cavePlant));
			var reads = codes.Where(c => c.LoadsField(cavePlant)).ToList();
			if (reads.Count != 1)
			{
				Log.Error($"[Harmony3StrictCompat] UI Rethemed - Plants PlantHere.Cells reads cavePlant {reads.Count} times instead of once, light warning left as it is");
				return codes;
			}
			reads[0].operand = AccessTools.Field(typeof(PlantProperties), nameof(PlantProperties.diesToLight));
			return codes;
		}
	}

	// ---- UI Rethemed - Plants + Searchable Menus: empty card in the plant picker ----------------------------------------
	// Searchable Menus' prefix on the FloatMenu constructor inserts its search row (FloatSubMenus.FloatMenuSearch, from the Float Sub-Menus library) as the first option
	// of any menu at or over its threshold. UI Rethemed - Plants builds one card per option of the game's "plant to grow"
	// menu, so the search row becomes a blank card under "Other" ("A choice another mod added to the menu"). Prefix on
	// the picker's constructor: the search row is taken out of the list. The picker has its own search field, and if
	// the picker fails and reopens the game's menu from the same list, Searchable Menus adds its row again.
	static class UirPlantsNoSearchRowCard
	{
		static Type searchRow;

		internal static void Init(Harmony harmony)
		{
			searchRow = AccessTools.TypeByName("FloatSubMenus.FloatMenuSearch");
			if (searchRow == null || AccessTools.TypeByName("UIRethemed.Plants.PlantPicker") is not { } picker) return;
			var ctor = AccessTools.Constructor(picker, [typeof(List<IPlantToGrowSettable>), typeof(List<FloatMenuOption>), typeof(string)]);
			if (ctor == null)
			{
				Log.Error("[Harmony3StrictCompat] UIRethemed.Plants.PlantPicker constructor no longer takes (settables, options, title): its mod updated, remove or redo this fix");
				return;
			}
			harmony.Patch(ctor, prefix: new HarmonyMethod(typeof(UirPlantsNoSearchRowCard), nameof(DropSearchRow)));
		}

		static void DropSearchRow(List<FloatMenuOption> options) => options?.RemoveAll(searchRow.IsInstanceOfType);
	}

	// ---- Living Bonds: skygazing guest runs in circles outside recreation hours ----------------------------------------
	// JobDriver_FamilySkygaze gains joy through JoyUtility.JoyTickCheckEnd, which ends the job (InterruptForced) when
	// the pawn's timetable hour does not allow joy. The lord duty then gives the job again at another random cell, so
	// the pawn walks from cell to cell for the whole gathering (2026-12-14, Bongo: 15 jobs in 300 ticks). Vanilla
	// gathering jobs set doUntilGatheringEnded, which skips that test; the postfix sets it here too.
	static class LivingBondsSkygazeOffSchedule
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("LivingBonds.JobGiver_FamilySkygaze:TryGiveJob") is { } give)
				harmony.Patch(give, postfix: new HarmonyMethod(typeof(LivingBondsSkygazeOffSchedule), nameof(UntilGatheringEnds)));
		}

		static void UntilGatheringEnds(Job __result)
		{
			if (__result != null)
				__result.doUntilGatheringEnded = true;
		}
	}

	// ---- Living Bonds: colonists pick chairs inside the prison for shared activities ----------------------------------
	// LivingBondsUtility.TryFindPairOfChairs (read book together, shared drink, casual interactions) takes the nearest
	// two adjacent seats and tests forbidden, reservation, reach and allowed area only: no room test, where vanilla
	// chair searches use IsSociallyProper (2026-12-15, Sarmiento and Xilichite reading in the prison). Both seats go
	// through ReservationUtility.CanReserveSittableOrSpot, so while that search runs, a seat in a prison cell cannot
	// be reserved by a non-prisoner and the search moves on to the next pair.
	static class LivingBondsNoPrisonChairs
	{
		[ThreadStatic] static bool searching;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("LivingBonds.LivingBondsUtility:TryFindPairOfChairs") is not { } find
				|| Harmony3StrictCompatMod.Target("Verse.AI.ReservationUtility:CanReserveSittableOrSpot", args: [typeof(Pawn), typeof(IntVec3), typeof(Thing), typeof(bool)]) is not { } canReserve)
				return;
			harmony.Patch(find, prefix: new HarmonyMethod(typeof(LivingBondsNoPrisonChairs), nameof(Begin)),
				finalizer: new HarmonyMethod(typeof(LivingBondsNoPrisonChairs), nameof(End)));
			harmony.Patch(canReserve, postfix: new HarmonyMethod(typeof(LivingBondsNoPrisonChairs), nameof(NotInPrison)));
		}

		static void Begin() => searching = true;

		static void End() => searching = false;

		static void NotInPrison(Pawn pawn, IntVec3 exactSittingPos, ref bool __result)
		{
			if (__result && searching && !pawn.IsPrisoner && exactSittingPos.GetRoom(pawn.Map)?.IsPrisonCell == true)
				__result = false;
		}
	}

	// ---- VGE compact stove + [FSF] Complex Jobs: butchering there is Cooking work ------------------------------------
	// The compact stove inherits the butcher table's recipes (VEF RecipeInheritanceExtension), but its only work giver
	// is VGE_DoBillsCook (Cooking). Complex Jobs moves butchering into its own FSFButcher work type, so a pawn with
	// Butcher on and Cooking off never touches a butcher bill on the stove (2026-12-15, 38 devourer corpses).
	// 1.7/Patches/VGE_CompactStoveButcherWork.xml adds a second giver for the stove in FSFButcher and gives both this
	// class. It names itself while it searches the bench; the postfix on Bill.PawnAllowedToStartAnew then lets the
	// butcher giver start only butchery recipes (specialProducts Butchery) and the cooking giver only the rest.
	// Every other work giver leaves the field null and is not affected.
	public class WorkGiver_DoBillSplitButchery : WorkGiver_DoBill
	{
		[ThreadStatic] static WorkGiverDef searching;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("RimWorld.Bill:PawnAllowedToStartAnew") is { } allowed)
				harmony.Patch(allowed, postfix: new HarmonyMethod(typeof(WorkGiver_DoBillSplitButchery), nameof(OwnSideOnly)));
		}

		public override Job JobOnThing(Pawn pawn, Thing thing, bool forced = false)
		{
			var outer = searching;
			searching = def;
			try { return base.JobOnThing(pawn, thing, forced); }
			finally { searching = outer; }
		}

		static void OwnSideOnly(Bill __instance, ref bool __result)
		{
			if (!__result || searching == null) return;
			bool butchery = __instance.recipe?.specialProducts?.Contains(SpecialProductType.Butchery) == true;
			if (butchery != (searching.workType?.defName == "FSFButcher"))
				__result = false;
		}
	}

	// ---- Comfort Bunny: map camera aspect stays pinned after a "receive toy" photo -------------------------------------
	// ReceivePhoto.Render borrows Find.Camera, sets aspect 4:3 and afterwards writes the old value back. Any write to
	// Camera.aspect makes Unity stop following the render target's shape, so from the first photo on the map camera
	// keeps the screen's 16:9 for every later off-screen render: UI Rethemed - Saves renders it into a 512x512 square
	// and its save pictures come out squeezed sideways (2026-12-15: photo 07:11, every preview from 07:16 on).
	// Finalizer: hand the aspect back to Unity once the photo is done, also when Render throws.
	static class ComfortBunnyPhotoAspect
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("ComfortBunny.ReceivePhoto:Render") is { } render)
				harmony.Patch(render, finalizer: new HarmonyMethod(typeof(ComfortBunnyPhotoAspect), nameof(FollowTargetAgain)));
		}

		static void FollowTargetAgain()
		{
			var camera = Find.Camera;
			if (camera != null) camera.ResetAspect();
		}
	}

	// ---- Hauler's Dream: items left on the floor beside storage that has room ------------------------------------------
	// StorageCommitments.MeasureGroupUncached stops counting a storage group's room once it has seen EnoughFor(def) =
	// 24 stacks' worth and reports that floor as the room (ObservedFloor). FreeUnitsFor then subtracts what other
	// haulers carry toward the group from the floor. For a stack limit of 1 (chunks, corpses, weapons, apparel) the
	// floor is 24 units: once others have 24 en route, the result is 0, Patch_IsGoodStoreCell_HonourCommitments
	// refuses every cell, and a pawn already unloading puts the rest on a home-area cell ("no storage for ..."),
	// although the group has room (2026-12-15: skips at 50 of 210 stacks, Shamble stored 7 of 24 chunks the second
	// Sarmiento claimed 24). Chunks dropped that way are never hauled again (no Haul designation).
	// Transpiler: the scan target becomes the floor plus every unit already claimed for that group and def. With room
	// for all of it the answer stays above the claims; with less room the scan runs to the end and the count is exact.
	static class HdRoomScanCountsClaims
	{
		static FieldInfo claims, rowGroup, rowDef, rowUnits;

		internal static void Init(Harmony harmony)
		{
			var scan = Harmony3StrictCompatMod.Target("HaulersDream.StorageCommitments:MeasureGroupUncached");
			if (scan == null || Harmony3StrictCompatMod.Target("HaulersDream.StorageCommitments:EnoughFor") == null) return;
			claims = AccessTools.Field(AccessTools.TypeByName("HaulersDream.HaulersDreamGameComponent"), "storageClaims");
			var row = AccessTools.TypeByName("HaulersDream.Core.StorageClaimRow");
			rowGroup = AccessTools.Field(row, "Group");
			rowDef = AccessTools.Field(row, "Def");
			rowUnits = AccessTools.Field(row, "Units");
			if (claims == null || rowGroup == null || rowDef == null || rowUnits == null)
			{
				Log.Error("[Harmony3StrictCompat] Hauler's Dream storage claim rows not found: its mod updated, redo the room scan fix");
				return;
			}
			harmony.Patch(scan, transpiler: new HarmonyMethod(typeof(HdRoomScanCountsClaims), nameof(AddClaimsToTarget)));
		}

		static IEnumerable<CodeInstruction> AddClaimsToTarget(IEnumerable<CodeInstruction> instructions)
		{
			int added = 0;
			foreach (var ins in instructions)
			{
				yield return ins;
				if (ins.operand is MethodInfo m && m.Name == "EnoughFor")
				{
					yield return new CodeInstruction(OpCodes.Ldarg_2);   // group
					yield return new CodeInstruction(OpCodes.Ldarg_1);   // thing
					yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(HdRoomScanCountsClaims), nameof(PlusClaims)));
					added++;
				}
			}
			if (added != 1)
				Log.Error($"[Harmony3StrictCompat] Hauler's Dream MeasureGroupUncached has {added} EnoughFor calls (expected 1): its mod updated, redo the room scan fix");
		}

		static int PlusClaims(int enough, ISlotGroup group, Thing thing)
		{
			if (group == null || thing == null || !(claims.GetValue(null) is Array rows) || rows.Length == 0) return enough;
			long total = enough;
			foreach (object row in rows)
				if (ReferenceEquals(rowGroup.GetValue(row), group) && ReferenceEquals(rowDef.GetValue(row), thing.def))
					total += Math.Max(0, (int)rowUnits.GetValue(row));
			return (int)Math.Min(total, int.MaxValue - 1);
		}
	}

	// ---- Forgetful Mech Resurrection: save error after a mechanitor dies ----------------------------------------------
	// The mod keeps two tables: mechRefs (dead mech -> its mechanitor) and mechanitorMechs (mechanitor -> their dead
	// mechs). On save it drops dead mechanitors from the second only. When one of their mech corpses is gone later,
	// RemoveMech looks the mechanitor up with the plain indexer and throws KeyNotFoundException, so every save from
	// then on loses the mod's data (2026-12-14, enemy mechanitor "Lakin"). Prefix: with no entry left for the
	// mechanitor only the mech's own reference is removed.
	static class ForgetfulMechDeadMechanitor
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("ForgetfulMechResurrection.GameComponent_ForgetfulMechResurrection:RemoveMech") is { } remove)
				harmony.Patch(remove, prefix: new HarmonyMethod(typeof(ForgetfulMechDeadMechanitor), nameof(DropOrphan)));
		}

		static bool DropOrphan(Pawn __0, Dictionary<Pawn, Pawn> ___mechRefs, IDictionary ___mechanitorMechs)
		{
			if (!___mechRefs.TryGetValue(__0, out var mechanitor) || ___mechanitorMechs.Contains(mechanitor))
				return true;
			___mechRefs.Remove(__0);
			return false;
		}
	}

	// ---- Reinforced Mechanoid 2: droids get an "Equip" option on anything ---------------------------------------------
	// FloatMenuOptionProvider_MachineEquip.GetSingleOptionFor is a copy of vanilla's equip provider without its first
	// test, so a Buffer or Spartan droid is offered "Equip" on furniture, items and corpses; the vanilla Equip job then
	// despawns the thing into the weapon slot. Prefix: no option for a thing without CompEquippable, as in vanilla.
	static class Rm2EquipOnlyEquipment
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("ReinforcedMechanoids.FloatMenuOptionProvider_MachineEquip:GetSingleOptionFor") is not { } option) return;
			harmony.Patch(option, prefix: new HarmonyMethod(typeof(Rm2EquipOnlyEquipment), nameof(OnlyEquipment)));
		}

		static bool OnlyEquipment(Thing clickedThing, ref FloatMenuOption __result)
		{
			if (clickedThing.TryGetComp<CompEquippable>() != null) return true;
			__result = null;
			return false;
		}
	}

	// ---- Gestalt Engine (Reinforced Mechanoid 2): mechs linked to the engine stay uncontrolled ----------------------
	// A level 0 engine has no control group, but the mod adds the +6 of its hidden pawn's mechlink to the bandwidth, so
	// the engine shows 6 and offers "Connect mechanoid". The linked mech uses bandwidth without ever being controlled
	// ("Insufficient bandwidth") and can go feral. Level 1 adds a group but leaves linked mechs out of it, and the
	// engine does not reconnect a mech it already oversees. Bandwidth is 0 while the engine has no control group, and
	// linked mechs without a group are assigned after every level change and spawn (load included).
	static class GestaltEngineControlGroups
	{
		static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Pawn, object> enginePawns = new();

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("GestaltEngine.CompGestaltEngine:PostSpawnSetup") is not { } spawn
				|| Harmony3StrictCompatMod.Target("GestaltEngine.CompGestaltEngine:SetLevel") is not { } setLevel) return;
			// Fingerprints only: the two values this fix brings back in line.
			Harmony3StrictCompatMod.Target("GestaltEngine.Pawn_MechanitorTracker_TotalBandwidth:Postfix");
			if (Harmony3StrictCompatMod.Target("GestaltEngine.Pawn_MechanitorTracker_TotalAvailableControlGroups:Postfix") is { } groups)
				harmony.Patch(groups, prefix: new HarmonyMethod(typeof(GestaltEngineControlGroups), nameof(NamelessPawnIsNoEngine)));
			if (Harmony3StrictCompatMod.Target("RimWorld.WealthWatcher:ForceRecount") is { } recount)
				harmony.Patch(recount, finalizer: new HarmonyMethod(typeof(GestaltEngineControlGroups), nameof(RecountMustNotAbortMapInit)));
			var assign = new HarmonyMethod(typeof(GestaltEngineControlGroups), nameof(AssignLinkedMechs));
			harmony.Patch(spawn, postfix: assign);
			harmony.Patch(setLevel, postfix: assign);
			// Last: the mod's own postfix on this getter replaces the result.
			harmony.Patch(AccessTools.PropertyGetter(typeof(Pawn_MechanitorTracker), nameof(Pawn_MechanitorTracker.TotalBandwidth)),
				postfix: new HarmonyMethod(typeof(GestaltEngineControlGroups), nameof(NoBandwidthWithoutGroup)) { priority = Priority.Last });
		}

		// The mod's postfix reads pawn.Name.ToStringFull of any mechanitor that is no engine. A pawn without a name
		// throws there: Altered Carbon's nameless stack preview pawn gets a mechlink hediff from an AV xenotype gene
		// while a neural stack's market value is read. During a load that is Map.FinalizeInit's wealth recount, and
		// the exception ends FinalizeInit before any map component's FinalizeInit: Prisoner Realism then never
		// repaints its Prison Commons / Prison Work areas and the next save writes them empty (seen 2026-12-12,
		// 12-13 and 12-15, "Error in Map.FinalizeLoading()"). An engine's pawn always has a name, so a nameless
		// pawn needs nothing from that postfix.
		// __0, not __instance: the patched method is a static postfix, and Harmony passes null for the __instance of
		// a static method, whatever its own parameters are called. That null threw here on every call (2026-12-16:
		// the engine failed to spawn on load, and surgery on a mechanitor ended at the anesthetic).
		static bool NamelessPawnIsNoEngine(Pawn_MechanitorTracker __0) => __0?.Pawn?.Name != null;

		// Same data loss from any other mod's exception under a stat worker: a wealth recount that throws is logged
		// and the map goes on initialising with the wealth it had.
		static Exception RecountMustNotAbortMapInit(Exception __exception)
		{
			if (__exception != null)
				Log.Error($"[Harmony3StrictCompat] wealth recount threw; swallowed so the map finishes initialising (map components would otherwise skip FinalizeInit):\n{__exception}");
			return null;
		}

		static void NoBandwidthWithoutGroup(Pawn_MechanitorTracker __instance, ref int __result)
		{
			if (__result > 0 && enginePawns.TryGetValue(__instance.Pawn, out _) && __instance.TotalAvailableControlGroups == 0)
				__result = 0;
		}

		static void AssignLinkedMechs(Pawn ___dummyPawn)
		{
			enginePawns.GetValue(___dummyPawn, static _ => new object());
			var tracker = ___dummyPawn.mechanitor;
			if (tracker.controlGroups.Count == 0) return;
			// Copy: OverseenPawns is one reused list, and assigning a mech refills it.
			foreach (var mech in tracker.OverseenPawns.ToList())
				if (!tracker.controlGroups.Any(g => g.AssignedMechs.Any(a => a.pawn == mech)))
					tracker.AssignPawnControlGroup(mech);
		}
	}

	// ---- UI Rethemed - Loading Screen: a long status is cut short in the title bar ---------------------------------
	// LoadingWindow.TitleBar draws the status in the medium font in a 776 px window and truncates what does not fit, so
	// Weather Reimagined's "preparing snow and shadows on the map (195 / 1234)" loses its numbers and ends in two
	// ellipses (the cut and the marching dots). A status too wide for the medium font is drawn here instead, in the
	// largest font size from medium down to small at which it fits: the original gets an empty title and no dots, and
	// still draws the bar and the icon.
	// ponytail: the 42 px text start and 8 px right margin copy CoreWidgets.TitleBar; a status too long for the small
	// size is still truncated.
	static class UirLoadingLongTitleSmallFont
	{
		static string title, dots;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("UIRethemed.LoadingScreen.LoadingWindow:TitleBar") is not { } bar) return;
			harmony.Patch(bar, prefix: new HarmonyMethod(typeof(UirLoadingLongTitleSmallFont), nameof(TakeLongTitle)),
				postfix: new HarmonyMethod(typeof(UirLoadingLongTitleSmallFont), nameof(DrawLongTitle)));
		}

		static void TakeLongTitle(Rect bar, ref string doing, ref string marching)
		{
			title = null;
			if (doing.NullOrEmpty()) return;
			Text.Font = GameFont.Medium;
			float width = Text.CalcSize(doing).x;
			Text.Font = GameFont.Small;
			if (width + 32f <= bar.width - 50f) return;   // fits with its dots: the mod draws it
			title = doing;
			dots = marching ?? "";
			doing = "";
			marching = "";
		}

		static void DrawLongTitle(Rect bar)
		{
			if (title == null) return;
			Text.Font = GameFont.Small;
			int smallest = Text.CurFontStyle.fontSize > 0 ? Text.CurFontStyle.fontSize : Text.CurFontStyle.font.fontSize;
			Text.Font = GameFont.Medium;
			if (!Text.CurFontStyle.font.dynamic) Text.Font = GameFont.Small;   // a bitmap font has one size: small as a whole
			var style = Text.CurFontStyle;
			int normal = style.fontSize, size = normal > 0 ? normal : style.font.fontSize;
			Text.Anchor = TextAnchor.MiddleLeft;
			Text.WordWrap = false;
			GUI.color = Color.white;
			try
			{
				// The largest size from medium down to small at which the whole status and its dots fit.
				float x = bar.x + 42f, dotsWidth, room;
				while (true)
				{
					style.fontSize = size;
					dotsWidth = Text.CalcSize("...").x + 4f;
					room = bar.xMax - 8f - dotsWidth - x;
					if (size <= smallest || Text.CalcSize(title).x <= room) break;
					size--;
				}
				string shown = title.Truncate(room);
				float width = Mathf.Min(Text.CalcSize(shown).x, room);
				Widgets.Label(new Rect(x, bar.y, width + 2f, bar.height), shown);
				Widgets.Label(new Rect(x + width, bar.y, dotsWidth, bar.height), dots);
			}
			finally
			{
				style.fontSize = normal;
				Text.Font = GameFont.Small;
				Text.Anchor = TextAnchor.UpperLeft;
				Text.WordWrap = true;
			}
		}
	}

	// ---- UI Rethemed - Inspector Tabs: Compare gear sets a wielder's melee numbers against a bare weapon ------------
	// Vanilla's melee DPS and armor penetration stats add the bonuses of the pawn holding the weapon
	// (StatWorker_MeleeAverageDPS.GetCurrentWeaponUser). The equipped side has one, the compared weapon on the ground
	// has none, so the window favours whatever is equipped (2026-12-12: x1.22 damage and x2.2 penetration on one side
	// only). While GearTab.AddCompared builds the compared side, that weapon's user is the comparing pawn.
	// ponytail: bonuses the equipped weapon itself gives the pawn count for both sides; unequip it to rule them out.
	static class UirCompareSameWielder
	{
		static Thing compared;
		static Pawn wielder;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("UIRethemed.InspectorTabs.GearTab:AddCompared") is not { } add) return;
			if (Harmony3StrictCompatMod.Target("RimWorld.StatWorker_MeleeAverageDPS:GetCurrentWeaponUser") is not { } user) return;
			harmony.Patch(user, postfix: new HarmonyMethod(typeof(UirCompareSameWielder), nameof(ComparingPawn)));
			harmony.Patch(add, prefix: new HarmonyMethod(typeof(UirCompareSameWielder), nameof(Begin)),
				finalizer: new HarmonyMethod(typeof(UirCompareSameWielder), nameof(End)));
		}

		static void Begin(Pawn pawn, Thing thing, bool isHeld)
		{
			if (isHeld) return;
			compared = thing;
			wielder = pawn;
		}

		static void End()
		{
			compared = null;
			wielder = null;
		}

		static void ComparingPawn(Thing weapon, ref Pawn __result)
		{
			if (compared != null && weapon == compared) __result = wielder;
		}
	}

	// ---- Alpha Genes: xenotype nullifier labels a germline xenotype Baseliner ---------------------------------------
	// CompTargetEffect_XenotypeNullifier.DoEffectOn calls SetXenotype(Baseliner), which clears the xenogenes and the
	// label but never the germline genes: an impid stays an impid by genes and reads "Baseliner", and her children no
	// longer inherit the xenotype (PregnancyUtility compares xenotypes, not genes). Transpiler: that one call goes
	// through Nullify, which then puts back the label the germline genes stand for. Pawns without one stay Baseliner.
	static class NullifierKeepsGermlineXenotype
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("AlphaGenes.CompTargetEffect_XenotypeNullifier:DoEffectOn") is not { } use) return;
			harmony.Patch(use, transpiler: new HarmonyMethod(typeof(NullifierKeepsGermlineXenotype), nameof(Relabel)));
		}

		static IEnumerable<CodeInstruction> Relabel(IEnumerable<CodeInstruction> instructions)
		{
			var set = AccessTools.Method(typeof(Pawn_GeneTracker), nameof(Pawn_GeneTracker.SetXenotype));
			int replaced = 0;
			foreach (var ins in instructions)
			{
				if (ins.Calls(set))
				{
					replaced++;
					ins.opcode = OpCodes.Call;
					ins.operand = AccessTools.Method(typeof(NullifierKeepsGermlineXenotype), nameof(Nullify));
				}
				yield return ins;
			}
			if (replaced != 1)
				Log.Error($"[Harmony3StrictCompat] Alpha Genes xenotype nullifier: expected 1 SetXenotype call, found {replaced}");
		}

		static void Nullify(Pawn_GeneTracker genes, XenotypeDef baseliner)
		{
			var before = genes.Xenotype;
			genes.SetXenotype(baseliner);
			if (before.inheritable)
				genes.SetXenotypeDirect(before);
			else if (genes.hybrid)
				genes.xenotypeName = "Hybrid".Translate();
			else if (genes.CustomXenotype is { inheritable: true } custom)
			{
				genes.xenotypeName = custom.name;
				genes.iconDef = custom.iconDef;
			}
			else if (FromGermline(genes) is { } germline)
				genes.SetXenotypeDirect(germline);
		}

		// A xenogerm implanted earlier already overwrote the label, so only the genes tell. Skin, hair and other
		// random-pick genes don't count: a born pawn carries only some of them. Most matching genes wins.
		static XenotypeDef FromGermline(Pawn_GeneTracker genes)
		{
			XenotypeDef best = null;
			int bestCount = 0;
			foreach (var xenotype in DefDatabase<XenotypeDef>.AllDefsListForReading)
			{
				if (!xenotype.inheritable) continue;
				var needed = xenotype.genes.Where(g => g.passOnDirectly && !g.RandomChosen).ToList();
				if (needed.Count <= bestCount || !needed.All(genes.HasEndogene)) continue;
				best = xenotype;
				bestCount = needed.Count;
			}
			return best;
		}
	}

	// ---- Apex Mechanoids: repair station auto-repair search stalls a tick ------------------------------------------
	// Every 2,500 ticks each idle repair station with auto-repair on walks all pawns on the map
	// (Building_RepairStation.TryFindAutoRepairCandidate). For every player mech, CanAutoRepairCallPawn first walks
	// every artificial building on the map (IsPawnClaimedByAnyRepairStation: about 20,000 here) and asks for a
	// path (CanReach, often a region flood), and only at the very end asks CanAcceptPawn, which refuses a mech
	// with no injury, no missing part and its weapon. Sampling profile 2026-12-09 (93 mechs): 88 ms in 4,272
	// ticks, all of it in a few single ticks.
	// Prefix with the same answer: the two cheap tests that the original runs last (auto-repair switched on for
	// the mech, CanAcceptPawn) run first; both only read state, and the original is an AND of all its tests, so
	// a false from either is the original's answer. A mech that passes goes through the original unchanged.
	static class ApexRepairStationCheapTestsFirst
	{
		static int calls, early;
		static bool reported;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("ApexMechanoids.Building_RepairStation:CanAutoRepairCallPawn") is not { } can) return;
			// Fingerprint only: the prefix relies on what these two do.
			Harmony3StrictCompatMod.Target("ApexMechanoids.Building_RepairStation:CanAcceptPawn");
			Harmony3StrictCompatMod.Target("ApexMechanoids.Building_RepairStation:TryFindAutoRepairCandidate");
			if (!typeof(Building_Enterable).IsAssignableFrom(can.DeclaringType))
			{
				Log.Error("[Harmony3StrictCompat] Apex Mechanoids Building_RepairStation is no longer a Building_Enterable: its mod updated, remove or redo this fix");
				return;
			}
			harmony.Patch(can, prefix: new HarmonyMethod(typeof(ApexRepairStationCheapTestsFirst), nameof(CheapTests)));
		}

		static bool CheapTests(Building_Enterable __instance, Pawn __0, ref bool __result)
		{
			// The original's own first tests cover these pawns; CanAcceptPawn is not written for them.
			if (__0 == null || __0.Dead || !__0.Spawned || !__0.RaceProps.IsMechanoid) return true;
			calls++;
			var repairable = __0.TryGetComp<CompMechRepairable>();
			bool pass = repairable != null && repairable.autoRepair && __instance.CanAcceptPawn(__0).Accepted;
			if (!pass) early++;
			if (!reported && calls >= 2000)
			{
				reported = true;
				Log.Message($"[Harmony3StrictCompat] Apex repair station search: {early} of {calls} mech checks answered before the building walk and path check");
			}
			if (pass) return true;
			__result = false;
			return false;
		}
	}

	// ---- Vanilla Furniture Expanded - Factory: a hopper with inserting off still counts as a better storage -------
	// Its postfix on StoreUtility.IsGoodStoreCell refuses the cell of a Building_FactoryHopper with allowInserting
	// off only when a pawn asks (carrier != null). The haulables list asks without a pawn
	// (StoreUtility.IsInValidBestStorage), so such a hopper keeps every lower-priority stack its filter accepts on
	// the list, and no pawn can ever get a job on them. Haul list probe 2026-11-24: two such hoppers at priority
	// Important kept 982 of 1,007 listed things without a job; every WorkGiver_HaulGeneral turn ran the store
	// search on all of them, 20-37 ms in one tick.
	// IsInValidBestStorage marks its own search; a postfix on IsGoodStoreCell (after the mod's) then refuses the
	// cell of a hopper with inserting off for that search too. Pawn searches and every other pawn-less caller are
	// untouched. A one-time line reports how many list checks it changed.
	static class VfeFactoryNoInsertHopperNotBetterStorage
	{
		[ThreadStatic] static int listChecks;
		static Type hopperType;
		static AccessTools.FieldRef<object, bool> allowInserting;
		static int refused;
		static bool reported;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("VanillaFurnitureExpandedFactory.StoreUtility_IsGoodStoreCell_Patch:Postfix") == null) return;
			hopperType = AccessTools.TypeByName("VanillaFurnitureExpandedFactory.Building_FactoryHopper");
			var field = hopperType == null ? null : AccessTools.Field(hopperType, "allowInserting");
			if (field == null || field.FieldType != typeof(bool))
			{
				Log.Error("[Harmony3StrictCompat] VanillaFurnitureExpandedFactory.Building_FactoryHopper.allowInserting no longer exists: its mod updated, remove or redo this fix");
				return;
			}
			allowInserting = AccessTools.FieldRefAccess<object, bool>(field);
			var me = typeof(VfeFactoryNoInsertHopperNotBetterStorage);
			harmony.Patch(AccessTools.Method(typeof(StoreUtility), nameof(StoreUtility.IsInValidBestStorage)),
				prefix: new HarmonyMethod(me, nameof(EnterListCheck)), finalizer: new HarmonyMethod(me, nameof(LeaveListCheck)));
			harmony.Patch(AccessTools.Method(typeof(StoreUtility), nameof(StoreUtility.IsGoodStoreCell)),
				postfix: new HarmonyMethod(me, nameof(NoInsertHopper)) { priority = Priority.Last });
		}

		// __state pairs the two: the finalizer only undoes a prefix that ran.
		static void EnterListCheck(out bool __state)
		{
			listChecks++;
			__state = true;
		}

		static void LeaveListCheck(bool __state)
		{
			if (__state) listChecks--;
		}

		static void NoInsertHopper(IntVec3 c, Map map, Pawn carrier, ref bool __result)
		{
			if (!__result || carrier != null || listChecks == 0) return;
			var parent = map.haulDestinationManager.SlotGroupParentAt(c);
			if (parent == null || !hopperType.IsInstanceOfType(parent) || allowInserting(parent)) return;
			__result = false;
			if (!reported && ++refused >= 200)
			{
				reported = true;
				Log.Message($"[Harmony3StrictCompat] Factory hoppers with inserting off: {refused} haul-list checks no longer count one as a better storage");
			}
		}
	}

	// ---- Show Me Your Tools + PAWN DEPTH ORDER: tool height follows the pawn's real draw height ------------------
	// SMYT puts the tool, hands and arms at the bare Pawn altitude plus a body layer (90 = over the body, -10 = under
	// it when facing north). The pawn itself is not drawn at the bare Pawn altitude: the game adds a fixed per-pawn
	// offset of up to one altitude step (Pawn_DrawTracker.SeededYOffset), and PAWN DEPTH ORDER replaces that offset
	// in a DrawPos postfix with its own, +0.1 for a pawn standing alone (273 body layers) and -0.26..+0.55 in a
	// crowd. So with that mod every "over the body" tool sat under the whole pawn. Seen 2026-12-05 on every worker
	// facing south; with SMYT's "tools match pawn depth" off (mote altitude, +0.18) the tool showed again. Every
	// "Pawn altitude" SMYT reads in these three methods gets the distance from there to the pawn's DrawPos added.
	static class SmytToolsAtPawnHeight
	{
		internal static void Init(Harmony harmony)
		{
			var add = new HarmonyMethod(typeof(SmytToolsAtPawnHeight), nameof(AddOwnOffset));
			foreach (var name in new[] { "JobEffects.ToolAnimator:SetDrawAltitudes", "JobEffects.ToolAnimator:DrawHolster", "JobEffects.ArmRenderer:DrawArms" })
				if (Harmony3StrictCompatMod.Target(name) is { } method)
					harmony.Patch(method, transpiler: add);
		}

		static IEnumerable<CodeInstruction> AddOwnOffset(IEnumerable<CodeInstruction> instructions, MethodBase original)
		{
			var altitudeFor = AccessTools.Method(typeof(Altitudes), nameof(Altitudes.AltitudeFor), new[] { typeof(AltitudeLayer) });
			// All three are static, so the parameter index is the argument index.
			int pawnArg = original.IsStatic ? Array.FindIndex(original.GetParameters(), p => p.ParameterType == typeof(Pawn)) : -1;
			int added = 0;
			CodeInstruction previous = null;
			foreach (var code in instructions)
			{
				yield return code;
				if (pawnArg >= 0 && code.Calls(altitudeFor) && previous != null && previous.LoadsConstant((long)AltitudeLayer.Pawn))
				{
					yield return new CodeInstruction(OpCodes.Ldarg, pawnArg);
					yield return CodeInstruction.Call(typeof(SmytToolsAtPawnHeight), nameof(OwnOffset));
					yield return new CodeInstruction(OpCodes.Add);
					added++;
				}
				previous = code;
			}
			if (added == 0)
				Log.Error($"[Harmony3StrictCompat] {original.DeclaringType?.Name}.{original.Name} reads no Pawn altitude any more: Show Me Your Tools updated, redo the tool height fix");
		}

		static float OwnOffset(Pawn pawn)
		{
			if (pawn == null)
				return 0f;
			// DrawPos tweens from the map position, so an unspawned pawn (SMYT's settings preview) keeps the seeded offset.
			return pawn.Spawned ? pawn.DrawPos.y - AltitudeLayer.Pawn.AltitudeFor() : pawn.Drawer.SeededYOffset;
		}
	}

	// ---- WOWGAG's Performance Patch: "fight target reuse" looks up the validator's method on every call ---------
	// Its prefix and postfix on AttackTargetFinder.BestAttackTarget (GppFightTarget.Pre / Post) remember each
	// searcher's last target and, to know whether a later call asks the same question, compare the validator
	// delegate's Method. A turret hands over a new delegate on every search, so the runtime resolves the method
	// from the code address again each time (Delegate.FindMethodHandle). Sampling profiles 2026-11-22: 2.5 s and
	// 3.1 s in 3 minutes, about half of all turret tick time and more than the search the reuse saves.
	// The one Delegate.Method call in each of the two methods goes through a table instead. What the runtime's
	// GetMethodImpl answer depends on is the key (code address, second address, target type, delegate type), so
	// the table returns the same MethodInfo the real call would. Left to the real call: combined delegates and
	// function-pointer wrappers (invocation count not 0), and methods in unloadable code, whose address can be
	// reused. Pre and Post only get here on the main thread (their own IsMain checks), so a plain dictionary is
	// enough. A one-time line reports real lookups against table hits.
	static class WppFightTargetCheapValidatorMethod
	{
		static AccessTools.FieldRef<Delegate, IntPtr> methodPtr, methodPtrAux;
		static AccessTools.FieldRef<MulticastDelegate, IntPtr> invocationCount;
		static readonly Dictionary<(IntPtr, IntPtr, Type, Type), MethodInfo> known = new();
		static int lookups, real;
		static bool reported;

		internal static void Init(Harmony harmony)
		{
			var pre = Harmony3StrictCompatMod.Target("GUIPerformancePatch.GppFightTarget:Pre");
			var post = Harmony3StrictCompatMod.Target("GUIPerformancePatch.GppFightTarget:Post");
			if (pre == null || post == null) return;
			if (AccessTools.Field(typeof(Delegate), "_methodPtr")?.FieldType != typeof(IntPtr)
				|| AccessTools.Field(typeof(Delegate), "_methodPtrAux")?.FieldType != typeof(IntPtr)
				|| AccessTools.Field(typeof(MulticastDelegate), "_invocationCount")?.FieldType != typeof(IntPtr))
			{
				Log.Error("[Harmony3StrictCompat] This runtime's Delegate has no _methodPtr / _methodPtrAux / _invocationCount of type IntPtr: WOWGAG fight target validator lookup left as it is");
				return;
			}
			methodPtr = AccessTools.FieldRefAccess<Delegate, IntPtr>("_methodPtr");
			methodPtrAux = AccessTools.FieldRefAccess<Delegate, IntPtr>("_methodPtrAux");
			invocationCount = AccessTools.FieldRefAccess<MulticastDelegate, IntPtr>("_invocationCount");
			var swap = new HarmonyMethod(typeof(WppFightTargetCheapValidatorMethod), nameof(UseTable));
			harmony.Patch(pre, transpiler: swap);
			harmony.Patch(post, transpiler: swap);
		}

		static IEnumerable<CodeInstruction> UseTable(IEnumerable<CodeInstruction> instructions, MethodBase original)
		{
			var codes = instructions.ToList();
			var getMethod = AccessTools.PropertyGetter(typeof(Delegate), nameof(Delegate.Method));
			var calls = codes.Where(c => c.Calls(getMethod)).ToList();
			if (calls.Count != 1)
			{
				Log.Error($"[Harmony3StrictCompat] GppFightTarget.{original.Name} reads Delegate.Method {calls.Count} times instead of once, validator lookup left as it is");
				return codes;
			}
			calls[0].opcode = OpCodes.Call;
			calls[0].operand = AccessTools.Method(typeof(WppFightTargetCheapValidatorMethod), nameof(MethodOf));
			return codes;
		}

		// Same stack shape as the call it replaces: (delegate) -> MethodInfo.
		static MethodInfo MethodOf(Delegate d)
		{
			if (d is not MulticastDelegate m || invocationCount(m) != IntPtr.Zero) return d.Method;
			var key = (methodPtr(d), methodPtrAux(d), d.Target?.GetType(), d.GetType());
			lookups++;
			if (!known.TryGetValue(key, out var method))
			{
				real++;
				method = d.Method;
				if (method.DeclaringType is { } type && !type.Assembly.IsCollectible) known[key] = method;
			}
			if (!reported && lookups >= 20000)
			{
				reported = true;
				Log.Message($"[Harmony3StrictCompat] Fight target validator method: {real} real lookups of {lookups}, {known.Count} validators known");
			}
			return method;
		}
	}

	// ---- Hospitality / Smarter Visitors: visitor questions wait as letters (personal tweak) ----------------------
	// Two questions open as modal windows that pause the game: Hospitality's "visitors are afraid to come (temperature
	// ...), let them in?" (IncidentWorker_VisitorGroup.AskForSafety -> ShowAskMayComeDialog, a Dialog_NodeTree) and
	// Smarter Visitors' "visitors are afraid to leave" (a Dialog_MessageBox from its stay-timer prefix). Stylish
	// Dialogs' per-category "open on arrival" settings only cover letters, so these ignored them. When Stylish
	// Dialogs' "Notice" category is set not to open by itself, both are sent as a letter of that category instead
	// (LetterDef H3SC_VisitorQuestion, classified Notice); clicking it opens the same question with the same buttons.
	// The game keeps running meanwhile:
	// - arriving: the group stays off the map until answered; answers call Hospitality's own SpawnGroup / MaybeRevisit
	//   / RefuseGuestsUntilWeHaveBeds / askForSafety, the same as its dialog's closures. Dismissed or timed out (one
	//   day): they do not come (no revisit roll).
	// - leaving: SvOnlyStayTimer holds the stay timer while the letter waits. Allow / Wait a little add 60000 / 2500
	//   ticks to the timer and to Smarter Visitors' delay record, as its buttons do. Deny (which also drops that
	//   record), dismiss or timeout end the hold, and the expired timer sends them home on the next tick.
	// The letter keeps what it needs (incident, parms, map / lord) in the save, so it survives a reload.
	public class VisitorQuestionLetter : ChoiceLetter
	{
		public bool leaving;
		public IncidentDef incident;
		public IncidentParms parms;
		public Map map;
		public Lord lord;

		static FieldInfo sdSettings;
		static FieldInfo sdOpenNotice;
		static MethodInfo spawnGroup, maybeRevisit, refuseUntilBeds, spawnDirection, setDelayValue;
		static Type guestBedType, hospMapComp;
		static FieldInfo askForSafety, svDelays;
		static Type svApproved;
		static AccessTools.FieldRef<Trigger_TicksPassed, int> duration = AccessTools.FieldRefAccess<Trigger_TicksPassed, int>("duration");

		internal static void Init(Harmony harmony)
		{
			var sdMod = AccessTools.TypeByName("StylishDialogs.StylishDialogsMod");
			if (sdMod == null || Harmony3StrictCompatMod.Target("StylishDialogs.CollageSettings:OpensOnArrival") == null) return;
			sdOpenNotice = AccessTools.Field(AccessTools.TypeByName("StylishDialogs.CollageSettings"), "openNotice");
			var settingsField = AccessTools.Field(sdMod, "Settings");
			if (sdOpenNotice == null || settingsField == null)
			{
				Log.Error("[Harmony3StrictCompat] Stylish Dialogs Settings / openNotice changed: visitor questions stay modal windows");
				return;
			}
			sdSettings = settingsField; // read on each check: the mod constructor replaces the instance
			var ask = Harmony3StrictCompatMod.Target("Hospitality.IncidentWorker_VisitorGroup:AskForSafety");
			spawnGroup = Harmony3StrictCompatMod.Target("Hospitality.IncidentWorker_VisitorGroup:SpawnGroup");
			maybeRevisit = Harmony3StrictCompatMod.Target("Hospitality.IncidentWorker_VisitorGroup:MaybeRevisit");
			spawnDirection = Harmony3StrictCompatMod.Target("Hospitality.IncidentWorker_VisitorGroup:GetSpawnDirection");
			refuseUntilBeds = Harmony3StrictCompatMod.Target("Hospitality.Hospitality_MapComponent:RefuseGuestsUntilWeHaveBeds");
			guestBedType = AccessTools.TypeByName("Hospitality.Building_GuestBed");
			hospMapComp = AccessTools.TypeByName("Hospitality.Hospitality_MapComponent");
			askForSafety = AccessTools.Field(hospMapComp, "askForSafety");
			if (ask != null && spawnGroup != null && maybeRevisit != null && spawnDirection != null && refuseUntilBeds != null
				&& guestBedType != null && askForSafety != null)
				harmony.Patch(ask, prefix: new HarmonyMethod(typeof(VisitorQuestionLetter), nameof(ArrivalAsLetter)));
			else if (ask != null)
				Log.Error("[Harmony3StrictCompat] Hospitality visitor group members changed: the arrival question stays a modal window");
			setDelayValue = Harmony3StrictCompatMod.Target("SmarterVisitors.SmarterVisitors:SetDelayValue");
			svApproved = AccessTools.TypeByName("SmarterVisitors.GameComponent_ApprovedLords");
			svDelays = AccessTools.Field(svApproved, "LordDelaysDictionary");
		}

		// Stylish Dialogs present and its "Notice" letters set not to open by themselves.
		internal static bool AsLetter => sdSettings?.GetValue(null) is { } s && !(bool)sdOpenNotice.GetValue(s);

		internal static bool Holds(Lord lord)
		{
			var letters = Find.LetterStack.LettersListForReading;
			for (int i = 0; i < letters.Count; i++)
				if (letters[i] is VisitorQuestionLetter q && q.leaving && q.lord == lord)
				{
					if (!q.TimeoutPassed) return true;
					Find.LetterStack.RemoveLetter(q);
					return false;
				}
			return false;
		}

		static bool ArrivalAsLetter(IncidentWorker __instance, IncidentParms parms, Map map, string reasons)
		{
			if (!AsLetter) return true;
			var dir = (Direction8Way)spawnDirection.Invoke(null, new object[] { map, parms.spawnCenter });
			string title = "VisitorsArrivedTitle".Translate(new NamedArgument(map.Parent, "WORLDOBJECT"), dir.LabelShort(), new NamedArgument(parms.faction, "FACTION"));
			var letter = Make(title, "VisitorsArrivedDesc".Translate(parms.faction, reasons), parms.faction, new LookTargets(parms.spawnCenter, map));
			letter.incident = __instance.def;
			letter.parms = parms;
			letter.map = map;
			letter.radioMode = true;
			Find.LetterStack.ReceiveLetter(letter);
			return false;
		}

		internal static void SendLeaving(string title, TaggedString text, Lord lord)
		{
			var letter = Make(title, text, lord.faction, new LookTargets(lord.ownedPawns));
			letter.leaving = true;
			letter.lord = lord;
			Find.LetterStack.ReceiveLetter(letter);
		}

		static VisitorQuestionLetter Make(string title, TaggedString text, Faction faction, LookTargets targets)
		{
			var def = DefDatabase<LetterDef>.GetNamed("H3SC_VisitorQuestion");
			var letter = (VisitorQuestionLetter)LetterMaker.MakeLetter(title, text, def, targets, faction);
			letter.title = title;
			letter.StartTimeout(GenDate.TicksPerDay);
			return letter;
		}

		// Vanilla opens a timed letter on its last tick; this one just goes away.
		public override bool ShouldAutomaticallyOpenLetter => false;

		public override IEnumerable<DiaOption> Choices
		{
			get
			{
				if (ArchivedOnly || TimeoutPassed)
				{
					yield return Option_Close;
					yield break;
				}
				if (leaving)
				{
					if (lord?.Map == null || !lord.Map.lordManager.lords.Contains(lord))
					{
						yield return Option_Close;
						yield break;
					}
					yield return Answer("SV.Deny".Translate(), ForgetDelays);
					yield return Answer("SV.WaitALittle".Translate(), () => Delay(2500));
					yield return Answer("SV.Allow".Translate(), () => Delay(60000));
				}
				else
				{
					if (incident?.Worker == null || parms?.faction == null || map == null || !Find.Maps.Contains(map)
						|| parms.faction.defeated || parms.faction.HostileTo(Faction.OfPlayer))
					{
						yield return Option_Close;
						yield break;
					}
					yield return Answer("VisitorsArrivedAccept".Translate(), Spawn);
					yield return Answer("VisitorsArrivedRefuse".Translate(), Refuse);
					if (!map.listerBuildings.allBuildingsColonist.Any(guestBedType.IsInstanceOfType))
						yield return Answer("VisitorsArrivedRefuseUntilBeds".Translate(), () =>
						{
							refuseUntilBeds.Invoke(null, new object[] { map });
							Refuse();
						});
					yield return Answer("VisitorsArrivedDontAskAgain".Translate(), () =>
					{
						Spawn();
						if (map.components.FirstOrDefault(hospMapComp.IsInstanceOfType) is { } comp) askForSafety.SetValue(comp, false);
					});
				}
				yield return Option_Postpone;
			}
		}

		DiaOption Answer(string label, Action action) => new DiaOption(label)
		{
			action = () =>
			{
				try { action?.Invoke(); }
				finally { Find.LetterStack.RemoveLetter(this); }
			},
			resolveTree = true
		};

		void Spawn() => spawnGroup.Invoke(incident.Worker, new object[] { parms, map });

		void Refuse() => maybeRevisit.Invoke(null, new object[] { parms, map, new FloatRange(2f, 5f) });

		// Smarter Visitors' Deny also drops the group's delay record, or the timer would grow by it again.
		void ForgetDelays()
		{
			if (svDelays != null && Current.Game.components.FirstOrDefault(svApproved.IsInstanceOfType) is { } comp)
				(svDelays.GetValue(comp) as IDictionary)?.Remove(lord);
		}

		void Delay(int ticks)
		{
			foreach (var transition in lord.Graph.transitions)
			{
				if (!transition.sources.Contains(lord.CurLordToil)) continue;
				foreach (var trigger in transition.triggers)
					if (Harmony3StrictCompatMod.svStayTimer.IsInstanceOfType(trigger))
					{
						duration((Trigger_TicksPassed)trigger) += ticks;
						setDelayValue?.Invoke(null, new object[] { lord, ticks });
						return;
					}
			}
		}

		// Answered or expired: the archived copy only offers Close, so drop the references (a lord or map that is gone
		// later would otherwise log unresolved references on every load).
		public override void Removed()
		{
			base.Removed();
			Forget();
		}

		void Forget()
		{
			parms = null;
			map = null;
			lord = null;
		}

		public override void ExposeData()
		{
			if (Scribe.mode == LoadSaveMode.Saving && TimeoutPassed) Forget();
			base.ExposeData();
			Scribe_Values.Look(ref leaving, "leaving");
			Scribe_Defs.Look(ref incident, "incident");
			Scribe_Deep.Look(ref parms, "parms");
			Scribe_References.Look(ref map, "map");
			Scribe_References.Look(ref lord, "lord");
		}
	}

	// ---- Vanilla: two hot paths in the tick, and tick pacing (personal tweak) ------------------------------------
	// Found with a sampling profile (dotnet-trace, 20 s at speed 3, 30 colonists, about 80 mechs and 200 animals,
	// 2026-11-20). Shares are of main-thread time; the tick as a whole was 76%.
	// 1. GenTypes.IsSealedWithCache, 29%: ThingWithComps.GetComp<T> calls it whenever a thing with three or more
	//    comps has no comp of exactly type T. It takes a lock around a dictionary on every call, and on this runtime
	//    that lock always goes through Monitor.Enter_Slowpath. Type.IsSealed is a flag read on CoreCLR (the cache
	//    dates from Mono), so the body becomes just that: same answer, no lock, no dictionary.
	// 2. ReachabilityCache.ClearForHostile, 27%: every door that opens or closes walks the whole reachability cache
	//    and asks pawn.HostileTo(door) once per cached entry, although many entries belong to the same pawn and
	//    many doors move in the same tick. For a door with a faction the answer depends only on the pawn and that
	//    faction, so it is asked once per pawn per faction per tick and remembered. A pawn that turns hostile in
	//    the middle of a tick is seen from the next tick on. Other callers and doors without a faction go to the
	//    real check. A one-time line reports lookups against real checks.
	// 3. Tick pacing. TickManagerUpdate runs at most "speed multiplier x 2" ticks in one frame (6 at 3x) and throws
	//    away whatever real time is left over, so ticks per second can never be more than 6 x frames per second:
	//    180 TPS needs 30 FPS in every single frame, and a frame that draws for 12 ms leaves 3.5 ms per tick. The
	//    limit becomes "x 4" (12 at 3x), so a slow frame is made up in the next one and frame rate is traded for
	//    tick rate. The 45 ms per-frame tick budget (the game's 22 FPS floor) is untouched. The first six 20 s
	//    windows at 3x in a session each log one line: TPS, FPS, mean tick time and how often each limit was hit.
	static class TickHotPaths
	{
		static readonly Dictionary<Thing, bool> hostile = new();
		static Faction hostileFaction;
		static int hostileTick = -1, lookups, checks;
		const float TicksPerFrameFactor = 4f;
		static readonly AccessTools.FieldRef<TickManager, System.Diagnostics.Stopwatch> tickClock =
			AccessTools.FieldRefAccess<TickManager, System.Diagnostics.Stopwatch>("clock");
		static readonly System.Diagnostics.Stopwatch window = new();
		static int frames, ticks, pastOldLimit, atNewLimit, pastBudget, linesLeft = 6;
		static double tickMs;
		static bool reported;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("Verse.GenTypes:IsSealedWithCache") is { } isSealed)
				harmony.Patch(isSealed, transpiler: new HarmonyMethod(typeof(TickHotPaths), nameof(NoLock)));
			if (Harmony3StrictCompatMod.Target("Verse.ReachabilityCache:ClearForHostile") is { } clear)
				harmony.Patch(clear, transpiler: new HarmonyMethod(typeof(TickHotPaths), nameof(AskOncePerPawn)));
			if (Harmony3StrictCompatMod.Target("Verse.TickManager:TickManagerUpdate") is { } update)
				harmony.Patch(update, postfix: new HarmonyMethod(typeof(TickHotPaths), nameof(Pacing)),
					transpiler: new HarmonyMethod(typeof(TickHotPaths), nameof(MoreTicksPerFrame)));
		}

		static IEnumerable<CodeInstruction> NoLock(IEnumerable<CodeInstruction> instructions) => new[]
		{
			new CodeInstruction(OpCodes.Ldarg_0),
			new CodeInstruction(OpCodes.Callvirt, AccessTools.PropertyGetter(typeof(Type), nameof(Type.IsSealed))),
			new CodeInstruction(OpCodes.Ret),
		};

		static IEnumerable<CodeInstruction> AskOncePerPawn(IEnumerable<CodeInstruction> instructions)
		{
			var codes = instructions.ToList();
			var live = AccessTools.Method(typeof(GenHostility), nameof(GenHostility.HostileTo), new[] { typeof(Thing), typeof(Thing) });
			var calls = codes.Where(c => c.Calls(live)).ToList();
			if (calls.Count != 1)
			{
				Log.Error($"[Harmony3StrictCompat] ReachabilityCache.ClearForHostile checks hostility {calls.Count} times instead of once, door hostility memo not applied");
				return codes;
			}
			calls[0].operand = AccessTools.Method(typeof(TickHotPaths), nameof(Hostile));
			return codes;
		}

		static IEnumerable<CodeInstruction> MoreTicksPerFrame(IEnumerable<CodeInstruction> instructions)
		{
			var codes = instructions.ToList();
			var twos = codes.Where(c => c.opcode == OpCodes.Ldc_R4 && c.operand is float f && f == 2f).ToList();
			if (twos.Count != 1)
			{
				Log.Error($"[Harmony3StrictCompat] TickManager.TickManagerUpdate has {twos.Count} ticks-per-frame factors instead of one, tick pacing not changed");
				return codes;
			}
			twos[0].operand = TicksPerFrameFactor;
			return codes;
		}

		static void Pacing(TickManager __instance)
		{
			if (linesLeft <= 0) return;
			if (__instance.Paused || __instance.TickRateMultiplier != 3f)
			{
				window.Reset();
				return;
			}
			if (!window.IsRunning)
			{
				frames = ticks = pastOldLimit = atNewLimit = pastBudget = 0;
				tickMs = 0;
				window.Restart();
				return;
			}
			int n = __instance.TicksThisFrame;
			double ms = tickClock(__instance).Elapsed.TotalMilliseconds;
			frames++;
			ticks += n;
			tickMs += ms;
			if (n > 6) pastOldLimit++;
			if (n >= 3 * TicksPerFrameFactor) atNewLimit++;
			if (ms > 45.454544) pastBudget++;
			double s = window.Elapsed.TotalSeconds;
			if (s < 20) return;
			Log.Message($"[Harmony3StrictCompat] Tick pacing at 3x over {s:F0} s: {ticks / s:F0} TPS of 180, {frames / s:F0} FPS, mean tick {tickMs / Math.Max(1, ticks):F1} ms; frames past the old 6-tick limit {100.0 * pastOldLimit / frames:F0}%, at the new limit {100.0 * atNewLimit / frames:F0}%, past the 45 ms tick budget {100.0 * pastBudget / frames:F0}%");
			linesLeft--;
			window.Reset();
		}

		// Same stack shape as the call it replaces: (pawn, thing) -> hostile.
		internal static bool Hostile(Thing pawn, Thing to)
		{
			if (to is not Building_Door || to.Destroyed || to.Faction is not { } faction || !UnityData.IsInMainThread) return pawn.HostileTo(to);
			int now = Find.TickManager.TicksGame;
			if (now != hostileTick || faction != hostileFaction)
			{
				hostile.Clear();
				hostileTick = now;
				hostileFaction = faction;
			}
			lookups++;
			if (!hostile.TryGetValue(pawn, out bool result))
			{
				checks++;
				hostile[pawn] = result = pawn.HostileTo(to);
			}
			if (!reported && lookups >= 200000)
			{
				reported = true;
				Log.Message($"[Harmony3StrictCompat] Door hostility memo: {lookups} lookups, {checks} real checks");
			}
			return result;
		}
	}

	// ---- Vanilla: every door that opens or closes walks the whole reachability cache ---------------------------
	// ReachabilityCache.ClearForHostile visits every cached entry and drops those whose pawn is hostile to the
	// door. DPA counts 2026-11-24 (calm colony, 262 pawns): 383 door events in 1,200 ticks, about 51,500 entries
	// walked each, 0.15 ms per tick (3.6% of the tick) with the per-entry hostility memo above already in place.
	// The entries belong to a few hundred pawns at most. A count of entries per pawn is kept beside each cache
	// (AddCachedResult, Clear, ClearFor); a door event asks hostility once per pawn that has entries. None
	// hostile: the walk would remove nothing and is skipped. Some hostile (raid, hostile prisoners): the game's
	// own walk runs as before.
	// Cross-check: the first 300 skips and every 256th after still run the walk and compare the entry count; a
	// walk that removes more than the counts say turns the shortcut off for the session, one that removes fewer
	// (another mod took entries out directly) falls back to the full walk until the cache's next Clear.
	static class DoorReachCacheWalk
	{
		sealed class Index
		{
			public readonly Dictionary<Pawn, int> entries = new();
			public bool complete; // false: the cache holds entries that were never counted
		}

		static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ReachabilityCache, Index> indexes = new();
		static readonly List<Pawn> hostileNow = new();
		static bool enabled = true, reported;
		static int events, skipped, checkedSkips, recounts;
		static long entriesNotWalked, pawnsAsked;

		internal static void Init(Harmony harmony)
		{
			var clearHostile = AccessTools.DeclaredMethod(typeof(ReachabilityCache), nameof(ReachabilityCache.ClearForHostile));
			if (Harmony3StrictCompatMod.Target("Verse.ReachabilityCache:AddCachedResult") is not { } add
				|| Harmony3StrictCompatMod.Target("Verse.ReachabilityCache:Clear") is not { } clear
				|| Harmony3StrictCompatMod.Target("Verse.ReachabilityCache:ClearFor") is not { } clearFor || clearHostile == null) return;
			var me = typeof(DoorReachCacheWalk);
			harmony.Patch(add, prefix: new HarmonyMethod(me, nameof(BeforeAdd)), postfix: new HarmonyMethod(me, nameof(AfterAdd)));
			harmony.Patch(clear, postfix: new HarmonyMethod(me, nameof(AfterClear)));
			harmony.Patch(clearFor, postfix: new HarmonyMethod(me, nameof(AfterClearFor)));
			harmony.Patch(clearHostile, prefix: new HarmonyMethod(me, nameof(BeforeDoorWalk)), postfix: new HarmonyMethod(me, nameof(AfterDoorWalk)));
		}

		static void BeforeAdd(ReachabilityCache __instance, out int __state) => __state = __instance.Count;

		// The original adds only a key it does not hold yet, so the count tells whether an entry was added.
		static void AfterAdd(ReachabilityCache __instance, TraverseParms traverseParams, int __state)
		{
			if (!enabled || __instance.Count <= __state) return;
			if (!indexes.TryGetValue(__instance, out var index))
				indexes.Add(__instance, index = new Index { complete = __state == 0 });
			var pawn = traverseParams.pawn;
			if (pawn == null) return;
			index.entries.TryGetValue(pawn, out int n);
			index.entries[pawn] = n + 1;
		}

		static void AfterClear(ReachabilityCache __instance)
		{
			if (!indexes.TryGetValue(__instance, out var index)) return;
			index.entries.Clear();
			index.complete = true;
		}

		static void AfterClearFor(ReachabilityCache __instance, Pawn p)
		{
			if (p != null && indexes.TryGetValue(__instance, out var index)) index.entries.Remove(p);
		}

		// __state: the entry count the walk must leave behind, or -1 when there is nothing to compare.
		static bool BeforeDoorWalk(ReachabilityCache __instance, Thing hostileTo, out int __state)
		{
			__state = -1;
			if (!UnityData.IsInMainThread)
			{
				// A worker thread's walk (WOWGAG replays clears on per-thread caches): full walk, counts no longer trusted.
				if (indexes.TryGetValue(__instance, out var theirs)) theirs.complete = false;
				return true;
			}
			hostileNow.Clear();
			if (!enabled || !indexes.TryGetValue(__instance, out var index) || !index.complete) return true;
			events++;
			int toRemove = 0;
			foreach (var kv in index.entries)
				if (TickHotPaths.Hostile(kv.Key, hostileTo))
				{
					hostileNow.Add(kv.Key);
					toRemove += kv.Value;
				}
			pawnsAsked += index.entries.Count;
			if (hostileNow.Count == 0)
			{
				skipped++;
				if (checkedSkips >= 300 && (skipped & 255) != 0)
				{
					entriesNotWalked += __instance.Count;
					if (!reported && events >= 300)
					{
						reported = true;
						Log.Message($"[Harmony3StrictCompat] Door reach-cache walk: {skipped} of {events} door events needed no walk (no cached pawn hostile to the door); {pawnsAsked} pawns asked, {entriesNotWalked} entries not walked so far, {checkedSkips} skips cross-checked against the full walk, {recounts} recounts");
					}
					return false;
				}
				checkedSkips++;
			}
			__state = __instance.Count - toRemove;
			return true;
		}

		static void AfterDoorWalk(ReachabilityCache __instance, int __state)
		{
			if (__state < 0 || !indexes.TryGetValue(__instance, out var index)) return;
			foreach (var pawn in hostileNow) index.entries.Remove(pawn);
			hostileNow.Clear();
			int left = __instance.Count;
			if (left == __state) return;
			if (left < __state)
			{
				enabled = false;
				Log.Error($"[Harmony3StrictCompat] Door reach-cache walk: the full walk removed {__state - left} entries more than the per-pawn counts hold, shortcut turned off for this session");
				return;
			}
			index.complete = false;
			if (recounts++ == 0)
				Log.Warning($"[Harmony3StrictCompat] Door reach-cache walk: the per-pawn counts were {left - __state} entries too high (something removed entries directly); full walk until the cache is cleared next");
		}
	}

	// ---- Vanilla (+ Apex Mechanoids): four per-tick walks that grow with a large fight ----------------------------
	// Sample of 2026-11-29 (247 raiders on a second map, 18 drafted colonists, two quest shuttles waiting, about
	// 1830 ticks): together about 1.8 s of a 16.7 s tick. Each shortcut gives the game's own answer; the first 300
	// uses of each also run the game's code and compare, and a difference turns that shortcut off for the session.
	//  - Tale relation text. TaleData_Pawn.GenerateFrom asks PawnRelationUtility.GetMostImportantColonyRelative for
	//    both pawns of a tale (a Wounded tale on every violent hit). That builds the free colonist and the prisoner
	//    list, and each of those rebuilds PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive, which walks
	//    every thing holder of every map for unspawned pawns (MapPawns.AllPawnsUnspawned keeps no list): 8 map walks
	//    per hit with two maps. Inside one RecordTale call nothing in the world changes, so the first list built
	//    there is copied and handed to the later relative lookups of the same tale.
	//  - Auto-undraft. AutoUndrafter.AnyHostilePreventingAutoUndraft runs for every drafted pawn in Wait_Combat on
	//    every tick interval and has AttackTargetsCache.GetPotentialTargetsFor list every hostile on the map
	//    (HostileTo per enemy) only to ask whether any is an active threat. The same sets are read with the same
	//    two tests, stopping at the first threat. Off when GetPotentialTargetsFor carries a patch other than the
	//    two kinds named at UnknownTargetListPatch; a pawn in a prison break or slave rebellion (extra target
	//    sets) or in Vanilla Psycasts Expanded's haywire set goes to the game's code.
	//  - Waiting shuttle. ShipJob_Wait asks CompShuttle.AllRequiredThingsLoaded on every tick; with
	//    requireAllColonistsOnMap that counts MapPawns.FreeColonists, the same unspawned-pawn walk. A spawned pawn
	//    that passes FreeColonists' own test is counted there and is not in the shuttle, and every colonist the
	//    shuttle counts as loaded (IsFreeColonist) passes that test too, so loaded < total and the answer is false.
	//  - Apex Mechanoids' postfix on Stance_Warmup.StanceTick reads the public field Stance_Busy.verb through
	//    Traverse on every warm-up tick of every pawn; Harmony's field cache takes a lock that the parallel draw
	//    workers contend for. The Traverse chain is replaced by a plain field read.
	static class FightTickWalks
	{
		const int CrossChecks = 300;

		internal static void Init(Harmony harmony)
		{
			var me = typeof(FightTickWalks);
			if (Harmony3StrictCompatMod.Target("RimWorld.PawnRelationUtility:GetMostImportantColonyRelative") is { } relative
				&& Harmony3StrictCompatMod.Target("RimWorld.PawnsFinder:get_AllMapsCaravansAndTravellingTransporters_Alive") is { } allAlive)
			{
				harmony.Patch(relative, prefix: new HarmonyMethod(me, nameof(RelativeBegin)), finalizer: new HarmonyMethod(me, nameof(RelativeEnd)));
				harmony.Patch(allAlive, prefix: new HarmonyMethod(me, nameof(AliveListReuse)), postfix: new HarmonyMethod(me, nameof(AliveListKeep)));
			}
			Harmony3StrictCompatMod.Target("VanillaPsycastsExpanded.Technomancer.HaywireManager:ChangeTargets", optional: true);   // fingerprint only
			if (Harmony3StrictCompatMod.Target("GUIPerformancePatch.GppTls:Transpile", optional: true) is { } tlsTranspile)   // fingerprint only; the body is the iterator
				Harmony3StrictCompatMod.Fingerprint("GUIPerformancePatch.GppTls:Transpile/MoveNext", AccessTools.EnumeratorMoveNext(tlsTranspile));
			Harmony3StrictCompatMod.Target("GUIPerformancePatch.GppAtcLock17:PostRead", optional: true);   // fingerprint only
			potentialTargets = Harmony3StrictCompatMod.Target("Verse.AI.AttackTargetsCache:GetPotentialTargetsFor");
			if (potentialTargets != null && Harmony3StrictCompatMod.Target("RimWorld.AutoUndrafter:AnyHostilePreventingAutoUndraft") is { } anyHostile)
			{
				undraftPawn = AccessTools.FieldRefAccess<AutoUndrafter, Pawn>("pawn");
				aggroPawns = AccessTools.FieldRefAccess<AttackTargetsCache, HashSet<Pawn>>("pawnsInAggroMentalState");
				factionlessPawns = AccessTools.FieldRefAccess<AttackTargetsCache, HashSet<Pawn>>("factionlessHumanlikes");
				harmony.Patch(anyHostile, prefix: new HarmonyMethod(me, nameof(UndraftFirstThreat)), postfix: new HarmonyMethod(me, nameof(UndraftCompare)));
			}
			if (Harmony3StrictCompatMod.Target("RimWorld.CompShuttle:get_AllRequiredThingsLoaded") is { } shuttleLoaded)
				harmony.Patch(shuttleLoaded, prefix: new HarmonyMethod(me, nameof(ShuttleColonistOutside)), postfix: new HarmonyMethod(me, nameof(ShuttleCompare)));
			if (Harmony3StrictCompatMod.Target("ApexMechanoids.Patch_Stance_Warmup_StanceTick:Postfix") is { } apexStance)
				harmony.Patch(apexStance, transpiler: new HarmonyMethod(me, nameof(ApexVerbFieldRead)));
		}

		// -- tale relation text --
		static readonly List<Pawn> aliveCopy = new();
		static bool aliveKept, listsOn = true, listsReported;
		[ThreadStatic] static bool inRelative;
		static int listTales, listReuses, listChecks;

		// Start and end of every TaleRecorder.RecordTale call.
		internal static void TaleBoundary() => aliveKept = false;

		static void RelativeBegin() => inRelative = true;

		static Exception RelativeEnd(Exception __exception)
		{
			inRelative = false;
			return __exception;
		}

		// __state: this call is a cross-check, the game's list is compared with the copy afterwards.
		static bool AliveListReuse(ref List<Pawn> __result, out bool __state)
		{
			__state = false;
			if (!listsOn || !inRelative || !aliveKept || !Harmony3StrictCompatMod.recordingTale || !UnityData.IsInMainThread) return true;
			if (listChecks < CrossChecks)
			{
				__state = true;
				return true;
			}
			listReuses++;
			__result = aliveCopy;
			return false;
		}

		static void AliveListKeep(List<Pawn> __result, bool __state)
		{
			if (!listsOn || !inRelative || !Harmony3StrictCompatMod.recordingTale || !UnityData.IsInMainThread) return;
			if (!aliveKept)
			{
				aliveCopy.Clear();
				aliveCopy.AddRange(__result);
				aliveKept = true;
				if (!listsReported && ++listTales >= 300)
				{
					listsReported = true;
					Log.Message($"[Harmony3StrictCompat] Tale relation lookup: {listTales} tales built the all-maps pawn list once and reused it {listReuses} more times; {listChecks} reuses cross-checked against a fresh list");
				}
				return;
			}
			if (!__state) return;
			listChecks++;
			listReuses++;
			bool same = __result.Count == aliveCopy.Count;
			for (int i = 0; same && i < aliveCopy.Count; i++)
				same = __result[i] == aliveCopy[i];
			if (same) return;
			listsOn = false;
			Log.Error("[Harmony3StrictCompat] Tale relation lookup: the all-maps pawn list changed inside one tale build, reuse turned off for this session");
		}

		// -- auto-undraft --
		static MethodBase potentialTargets;
		static AccessTools.FieldRef<AutoUndrafter, Pawn> undraftPawn;
		static AccessTools.FieldRef<AttackTargetsCache, HashSet<Pawn>> aggroPawns, factionlessPawns;
		static bool undraftOn = true, undraftPatchesRead, undraftReported;
		static int undraftCalls, undraftChecks;
		static long undraftTested, undraftListed;

		// __state: -1 no cross-check, else this shortcut's answer (0/1) for the game's own run to be compared with.
		static bool UndraftFirstThreat(AutoUndrafter __instance, ref bool __result, out int __state)
		{
			__state = -1;
			if (!undraftOn || !UnityData.IsInMainThread) return true;   // the shortcut reads the target sets without a lock
			if (!undraftPatchesRead)
			{
				undraftPatchesRead = true;
				if (Harmony.GetPatchInfo(potentialTargets) is { } info && UnknownTargetListPatch(info) is { } unknown)
				{
					undraftOn = false;
					Log.Warning("[Harmony3StrictCompat] Auto-undraft threat check: AttackTargetsCache.GetPotentialTargetsFor carries a patch this shortcut does not know (" + unknown + "), shortcut not used");
					return true;
				}
			}
			var pawn = undraftPawn(__instance);
			var cache = pawn.Map?.attackTargetsCache;
			if (cache == null || (haywire != null && haywire.Contains(pawn)) || PrisonBreakUtility.IsPrisonBreaking(pawn)
				|| (ModsConfig.IdeologyActive && SlaveRebellionUtility.IsRebelling(pawn)))
				return true;
			bool any = AnyActiveThreat(pawn, cache);
			undraftCalls++;
			if (undraftChecks < CrossChecks)
			{
				__state = any ? 1 : 0;
				return true;
			}
			if (!undraftReported && undraftCalls >= 2000)
			{
				undraftReported = true;
				Log.Message($"[Harmony3StrictCompat] Auto-undraft threat check: {undraftCalls} checks tested {undraftTested} targets instead of listing {undraftListed}; {undraftChecks} answers cross-checked against the game's");
			}
			__result = any;
			return false;
		}

		// Patches other mods put on GetPotentialTargetsFor, which this shortcut does not call. Known and allowed:
		//  - Vanilla Psycasts Expanded's postfix swaps the list for a searcher in HaywireManager.HaywireThings; such
		//    a pawn goes to the game's code.
		//  - a void prefix, postfix or finalizer that takes nothing but __state / __originalMethod cannot see or
		//    change the cache, the searcher or the list (WOWGAG's Performance Patch times the call this way).
		//  - WOWGAG's GppTls.Transpile (fingerprinted) only sends static field reads and writes to a per-thread
		//    slot while one of its worker threads runs the method; on the main thread the method is unchanged.
		//    (Its per-call slots for mods' own static fields, new 2026-12-16, can also serve the main thread inside a
		//    work item, but this vanilla method reads no such field.)
		//  - WOWGAG's GppAtcLock17.PostRead (fingerprinted) drops null entries from the returned list and returns at
		//    once unless a WOWGAG pool worker runs the method; the auto-undraft check runs on the main thread. Its
		//    PreRead / FinRead lock pair takes only __state and passes the rule above.
		// Returns the first patch that is none of these, or null.
		static HashSet<Thing> haywire;

		static string UnknownTargetListPatch(Patches info)
		{
			foreach (var transpiler in info.Transpilers)
				if (transpiler.PatchMethod.DeclaringType?.FullName != "GUIPerformancePatch.GppTls" || transpiler.PatchMethod.Name != "Transpile")
					return transpiler.owner + " transpiler " + transpiler.PatchMethod.DeclaringType?.Name + "." + transpiler.PatchMethod.Name;
			foreach (var patch in info.Prefixes.Concat(info.Postfixes).Concat(info.Finalizers))
			{
				var method = patch.PatchMethod;
				if (method.DeclaringType?.FullName == "VanillaPsycastsExpanded.Technomancer.HaywireManager" && method.Name == "ChangeTargets"
					&& info.Postfixes.Contains(patch)
					&& AccessTools.Field(method.DeclaringType, "HaywireThings")?.GetValue(null) is HashSet<Thing> things)
				{
					haywire = things;
					continue;
				}
				if (method.ReturnType == typeof(void) && method.GetParameters().All(p => p.Name == "__state" || p.Name == "__originalMethod"))
					continue;
				if (method.DeclaringType?.FullName == "GUIPerformancePatch.GppAtcLock17" && method.Name == "PostRead" && info.Postfixes.Contains(patch))
					continue;
				return patch.owner + " " + method.DeclaringType?.Name + "." + method.Name;
			}
			return null;
		}

		static void UndraftCompare(bool __result, int __state)
		{
			if (__state < 0) return;
			undraftChecks++;
			if (__result == (__state == 1)) return;
			undraftOn = false;
			Log.Error($"[Harmony3StrictCompat] Auto-undraft threat check: the game answered {__result}, the shortcut {__state == 1}; shortcut turned off for this session");
		}

		// The sets and tests of GetPotentialTargetsFor followed by AnyHostilePreventingAutoUndraft's own test.
		static bool AnyActiveThreat(Pawn pawn, AttackTargetsCache cache)
		{
			var faction = pawn.Faction;
			var hostile = faction != null ? cache.TargetsHostileToFaction(faction) : null;
			var aggro = aggroPawns(cache);
			var factionless = factionlessPawns(cache);
			undraftListed += (hostile?.Count ?? 0) + aggro.Count + factionless.Count;
			if (hostile != null)
				foreach (var target in hostile)
				{
					undraftTested++;
					if (pawn.HostileTo(target.Thing) && GenHostility.IsActiveThreatToPlayer(target)) return true;
				}
			foreach (var other in aggro)
			{
				undraftTested++;
				if (pawn.HostileTo(other) && GenHostility.IsActiveThreatToPlayer(other)) return true;
			}
			foreach (var other in factionless)
			{
				undraftTested++;
				if (pawn.HostileTo(other) && GenHostility.IsActiveThreatToPlayer(other)) return true;
			}
			return false;
		}

		// -- waiting shuttle --
		static bool shuttleOn = true, shuttleReported;
		static int shuttleCalls, shuttleChecks;

		// __state: this call is a cross-check, the game's answer must be false too.
		static bool ShuttleColonistOutside(CompShuttle __instance, ref bool __result, out bool __state)
		{
			__state = false;
			if (!shuttleOn || !__instance.requireAllColonistsOnMap) return true;
			var map = __instance.parent.Map;
			if (map == null) return true;
			var spawned = map.mapPawns.SpawnedPawnsInFaction(Faction.OfPlayer);
			bool anomaly = ModsConfig.AnomalyActive, outside = false;
			for (int i = 0; i < spawned.Count && !outside; i++)
			{
				var pawn = spawned[i];   // MapPawns.FreeHumanlikesOfFaction's test; the faction is the list's
				outside = (!anomaly || !pawn.IsSubhuman) && (pawn.HostFaction == null || pawn.IsSlave) && pawn.RaceProps.Humanlike;
			}
			if (!outside) return true;
			shuttleCalls++;
			if (shuttleChecks < CrossChecks)
			{
				__state = true;
				return true;
			}
			if (!shuttleReported && shuttleCalls >= 2000)
			{
				shuttleReported = true;
				Log.Message($"[Harmony3StrictCompat] Waiting shuttle: {shuttleCalls} \"everyone loaded?\" checks answered no from a colonist still on the map, without counting all pawns; {shuttleChecks} cross-checked against the game's answer");
			}
			__result = false;
			return false;
		}

		static void ShuttleCompare(bool __result, bool __state)
		{
			if (!__state) return;
			shuttleChecks++;
			if (!__result) return;
			shuttleOn = false;
			Log.Error("[Harmony3StrictCompat] Waiting shuttle: the game says everything is loaded while a colonist is still on the map; shortcut turned off for this session");
		}

		// -- Apex Mechanoids warm-up postfix --
		// ldarg.0; call Traverse.Create; ldstr "verb"; callvirt Field; callvirt GetValue<Verb>  ->  ldarg.0; ldfld verb
		static IEnumerable<CodeInstruction> ApexVerbFieldRead(IEnumerable<CodeInstruction> instructions)
		{
			var list = instructions.ToList();
			var verb = AccessTools.Field(typeof(Stance_Busy), "verb");
			int create = list.FindIndex(i => i.operand is MethodInfo { Name: "Create" } m && m.DeclaringType == typeof(Traverse));
			int get = list.FindIndex(i => i.operand is MethodInfo { Name: "GetValue" } m && m.DeclaringType == typeof(Traverse));
			bool known = verb != null && verb.FieldType == typeof(Verb) && create >= 1 && get == create + 3 && list[create - 1].IsLdarg(0)
				&& list[create + 1].operand as string == "verb"
				&& list.Count(i => i.operand is MethodInfo m && m.DeclaringType == typeof(Traverse)) == 3;
			for (int i = create; known && i <= get; i++)
				known = list[i].labels.Count == 0 && list[i].blocks.Count == 0;
			if (!known)
			{
				Log.Error("[Harmony3StrictCompat] Apex Mechanoids Stance_Warmup postfix no longer reads the verb through one Traverse chain: its mod updated, redo this fix");
				return list;
			}
			list.RemoveRange(create, get - create + 1);
			list.Insert(create, new CodeInstruction(OpCodes.Ldfld, verb));
			return list;
		}
	}

	// ---- Shambler fight job: one path per region and target instead of one per shambler ------------------------
	// JobGiver_ShamblerFight.MeleeAttackJob runs a full synchronous path (PathFinder.FindPathNow in mode
	// PassAllDestroyablePlayerOwnedThings, plus a cell flood fill in PathRequest.Validate) on every job search of
	// every hostile shambler, only to learn one of three things: no path (wait), a building in the way (attack
	// it) or neither (attack the target). A job search runs on each job expiry (240-540 ticks), when a shambler
	// is alerted and on every damage it takes (Pawn_JobTracker.CheckForJobOverride), so one shell hitting 20
	// shamblers runs 20 paths in that tick. Measured 2026-12-10 (204 shamblers under four Fortification coastal
	// batteries): 7.6 s of a 23.9 s tick sample, single ticks up to 149 ms.
	// A first version kept the answer per shambler and saved nothing: an idle shambler has no target, its first
	// hit gives it one, and that first search is the expensive one.
	// Each real path's answer is kept per (target, region the shambler stands in) and given to every shambler
	// asking from that region for that target while it still describes the situation: answer at most 300 ticks
	// old, target within 6 cells of where it was, and
	//  - "building in the way": that building still stands;
	//  - "attack the target": the asking shambler can reach the target on foot.
	// Not exact: shamblers of one region all get the building the first one's path met, and a route that opens
	// or closes elsewhere is noticed up to 300 ticks late. The first 300 answers given this way also run the
	// path; under 80% same turns the reuse off for the session with a yellow log line. No log line otherwise:
	// a 204-shambler fight stays under 2000 job searches.
	static class ShamblerPathReuse
	{
		const int MaxAge = 300, TargetDrift = 6, CrossChecks = 300, MaxPerTick = 2;

		struct Memo
		{
			public int tick;
			public Thing target, blocker;   // blocker null: nothing in the way
			public IntVec3 targetPos;
			public bool found;
		}

		static readonly Dictionary<long, Memo> memos = new();
		static Func<JobGiver_AIFightEnemy, IntRange> meleeExpiry;
		static bool on = true;
		static int checks, same;
		static int lastPawn, lastTick, lastCount;   // one shambler's kept answers in one tick

		internal static void Init(Harmony harmony)
		{
			var me = typeof(ShamblerPathReuse);
			// Fingerprint only: MakeJob below builds the job this method builds.
			if (Harmony3StrictCompatMod.Target("RimWorld.JobGiver_AIFightEnemy:MeleeAttackJob") == null) return;
			if (Harmony3StrictCompatMod.Target("RimWorld.JobGiver_ShamblerFight:MeleeAttackJob") is not { } melee) return;
			harmony.Patch(melee, prefix: new HarmonyMethod(me, nameof(Reuse)), postfix: new HarmonyMethod(me, nameof(Keep)));
		}

		static bool Key(Pawn pawn, Thing target, out long key)
		{
			key = 0;
			if (pawn.GetRegion() is not { } region) return false;
			key = ((long)target.thingIDNumber << 32) | (uint)region.id;
			return true;
		}

		// __state: 0 the game's path runs and its answer is kept, 1 the same plus a comparison with the kept
		// answer, 2 the kept answer was given.
		static bool Reuse(JobGiver_AIFightEnemy __instance, Pawn __0, Thing __1, ref Job __result, out int __state)
		{
			__state = 0;
			if (!UnityData.IsInMainThread)
			{
				__state = 2;   // worker thread: the game's path, nothing kept or compared
				return true;
			}
			if (!on || __0.Faction == Faction.OfPlayer) return true;
			int now = Find.TickManager.TicksGame;
			if (!Key(__0, __1, out long key) || !memos.TryGetValue(key, out var memo) || !Usable(memo, __0, __1, now)) return true;
			if (lastPawn != __0.thingIDNumber || lastTick != now)
			{
				lastPawn = __0.thingIDNumber;
				lastTick = now;
				lastCount = 0;
			}
			if (++lastCount > MaxPerTick) return true;   // a job that fails at once asks again in the same tick
			if (checks < CrossChecks)
			{
				__state = 1;
				return true;
			}
			if (meleeExpiry == null)   // made here, not in Init: a failure there would abort the mod constructor
			{
				try
				{
					meleeExpiry = AccessTools.MethodDelegate<Func<JobGiver_AIFightEnemy, IntRange>>(
						AccessTools.PropertyGetter(typeof(JobGiver_AIFightEnemy), "ExpiryInterval_Melee"));
				}
				catch (Exception e)
				{
					on = false;
					Log.Error("[Harmony3StrictCompat] Shambler fight job: cannot read ExpiryInterval_Melee, reuse turned off: " + e.Message);
					return true;
				}
			}
			__result = MakeJob(__instance, memo, __1);
			__state = 2;
			return false;
		}

		static bool Usable(Memo memo, Pawn pawn, Thing target, int now)
		{
			int age = now - memo.tick;
			if (memo.target != target || age < 0 || age > MaxAge || !target.Spawned
				|| !target.Position.InHorDistOf(memo.targetPos, TargetDrift))
				return false;
			if (!memo.found) return true;
			if (memo.blocker is { } blocker) return blocker.Spawned && blocker.Map == pawn.Map;
			return pawn.CanReach(target, PathEndMode.Touch, Danger.Deadly);
		}

		// JobGiver_ShamblerFight.MeleeAttackJob's two results; the attack job is JobGiver_AIFightEnemy.MeleeAttackJob's.
		static Job MakeJob(JobGiver_AIFightEnemy giver, Memo memo, Thing target)
		{
			if (!memo.found)
			{
				var wait = JobMaker.MakeJob(JobDefOf.Wait);
				wait.expiryInterval = meleeExpiry(giver).RandomInRange;
				return wait;
			}
			var job = JobMaker.MakeJob(JobDefOf.AttackMelee, memo.blocker ?? target);
			job.expiryInterval = meleeExpiry(giver).RandomInRange;
			job.checkOverrideOnExpire = true;
			job.expireRequiresEnemiesNearby = true;
			return job;
		}

		static void Keep(Pawn __0, Thing __1, Job __result, int __state)
		{
			if (__state == 2 || !on || __0.Faction == Faction.OfPlayer || !Key(__0, __1, out long key)) return;
			bool wait = __result?.def == JobDefOf.Wait;
			if (!wait && __result?.def != JobDefOf.AttackMelee)   // not one of the game's two results: nothing to keep
			{
				memos.Remove(key);
				return;
			}
			var attacked = wait ? null : __result.targetA.Thing;
			var blocker = attacked == __1 ? null : attacked;
			if (__state == 1 && memos.TryGetValue(key, out var old))
			{
				checks++;
				if (old.found == !wait && old.blocker == blocker) same++;
				if (checks == CrossChecks && same < CrossChecks * 8 / 10)
				{
					on = false;
					memos.Clear();
					Log.Warning($"[Harmony3StrictCompat] Shambler fight job: only {same} of {checks} kept path answers matched a fresh path; reuse turned off for this session");
					return;
				}
			}
			if (memos.Count > 4000) memos.Clear();
			memos[key] = new Memo { tick = Find.TickManager.TicksGame, target = __1, blocker = blocker, targetPos = __1.Position, found = !wait };
		}
	}

	// ---- Diagnostic: exact time per phase of the pawn tick ----------------------------------------------------
	// Off unless a file named "ticktrace.on" sits in the mod folder at startup. Then every game method that
	// Pawn.Tick and Pawn.TickInterval call directly (property getters excluded), those two, DoSingleTick and
	// TickList.Tick get a timestamp at entry and before each return. After every 3600 ticks, three times per
	// session, one log entry lists microseconds and calls per game tick for each, largest first. A sampling
	// profile cannot give this: its samples land on safe points and smear time onto the next lock or copy.
	// The timestamps wrap the method body only, so prefixes and postfixes other mods put on a timed method count
	// toward its caller. Each timed call costs about 50 ns itself; multiply by the call count to subtract it.
	static class TickTrace
	{
		static readonly Dictionary<MethodBase, int> index = new();
		static readonly List<string> names = new();
		static long[] time, started;
		static int[] calls;
		static int ticksSeen, reportsLeft = 3;

		internal static void Init(Harmony harmony, string modRoot)
		{
			var flag = Path.Combine(modRoot, "ticktrace.on");
			if (!File.Exists(flag)) return;
			string mode = File.ReadAllText(flag);
			// "reach" = the work search probe below instead of the tick timing.
			if (mode.Contains("reach"))
			{
				ReachProbe.Init(harmony);
				return;
			}
			// "haul" = the haulables list probe below instead of the tick timing.
			if (mode.Contains("haul"))
			{
				HaulListProbe.Init(harmony);
				return;
			}
			var doSingleTick = AccessTools.Method(typeof(TickManager), nameof(TickManager.DoSingleTick));
			// The file's text picks whose direct callees are timed: "stages" = the tick's stages (few calls a
			// tick, next to no overhead), anything else = the two pawn tick methods.
			MethodBase[] scan = mode.Contains("stages")
				? new MethodBase[] { doSingleTick, AccessTools.Method(typeof(Map), nameof(Map.MapPreTick)),
					AccessTools.Method(typeof(Map), nameof(Map.MapPostTick)), AccessTools.Method(typeof(World), nameof(World.WorldTick)) }
				: new MethodBase[] { AccessTools.Method(typeof(Pawn), "Tick"), AccessTools.Method(typeof(Pawn), "TickInterval") };
			var targets = scan.Append(doSingleTick).Append(AccessTools.Method(typeof(TickList), nameof(TickList.Tick))).Distinct().ToList();
			foreach (var root in scan)
				foreach (var c in PatchProcessor.GetOriginalInstructions(root))
					if (c.operand is MethodInfo m && m.DeclaringType?.Assembly == typeof(Pawn).Assembly && !m.IsSpecialName && !m.IsAbstract
						&& !m.IsGenericMethod && !m.DeclaringType.IsGenericType && m.GetMethodBody() != null && !targets.Contains(m))
						targets.Add(m);
			foreach (var m in targets)
			{
				index[m] = names.Count;
				names.Add($"{m.DeclaringType.Name}.{m.Name}");
			}
			time = new long[names.Count];
			started = new long[names.Count];
			calls = new int[names.Count];
			var wrap = new HarmonyMethod(typeof(TickTrace), nameof(Wrap));
			foreach (var m in targets)
			{
				try { harmony.Patch(m, transpiler: wrap); }
				catch (Exception e) { Log.Warning($"[Harmony3StrictCompat] tick trace: cannot time {names[index[m]]}: {e.Message}"); }
			}
			harmony.Patch(doSingleTick, postfix: new HarmonyMethod(typeof(TickTrace), nameof(Report)));
			Log.Message($"[Harmony3StrictCompat] tick trace on: {names.Count} methods timed (remove ticktrace.on from the mod folder to turn off)");
		}

		static IEnumerable<CodeInstruction> Wrap(IEnumerable<CodeInstruction> instructions, MethodBase original)
		{
			int i = index[original];
			yield return new CodeInstruction(OpCodes.Ldc_I4, i);
			yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(TickTrace), nameof(Enter)));
			foreach (var c in instructions)
			{
				if (c.opcode == OpCodes.Ret)
				{
					yield return new CodeInstruction(OpCodes.Ldc_I4, i) { labels = c.labels };
					yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(TickTrace), nameof(Exit)));
					c.labels = new List<Label>();
				}
				yield return c;
			}
		}

		static void Enter(int i) => started[i] = System.Diagnostics.Stopwatch.GetTimestamp();

		static void Exit(int i)
		{
			time[i] += System.Diagnostics.Stopwatch.GetTimestamp() - started[i];
			calls[i]++;
		}

		static void Report()
		{
			if (reportsLeft <= 0 || ++ticksSeen < 3600) return;
			double us = 1e6 / System.Diagnostics.Stopwatch.Frequency / ticksSeen;
			var sb = new StringBuilder($"[Harmony3StrictCompat] tick trace over {ticksSeen} ticks (microseconds per tick, calls per tick):");
			foreach (int i in Enumerable.Range(0, names.Count).OrderByDescending(i => time[i]))
				if (calls[i] > 0) sb.Append($"\n  {time[i] * us,8:F0}  {(double)calls[i] / ticksSeen,8:F1}  {names[i]}");
			Log.Message(sb.ToString());
			Array.Clear(time, 0, time.Length);
			Array.Clear(calls, 0, calls.Length);
			ticksSeen = 0;
			reportsLeft--;
		}
	}

	// ---- Diagnostic: what sits in the haulables list and why a hauler gets no job on it ------------------------
	// Off unless "ticktrace.on" in the mod folder contains the word "haul" at startup (it then replaces the tick
	// timing above). DPA counts 2026-11-24: a WorkGiver_HaulGeneral turn ran the store search on 800-1,100 listed
	// things and nearly all failed, 20-37 ms per turn; which things and why was not visible.
	// 600 and 4200 ticks after startup, one log entry per player home map: the list grouped by def, with for each
	// thing whether it lies outside storage or in storage that refuses it, whether a destination exists without a
	// pawn (the test that put it on the list), whether a higher-priority storage accepts its kind at all, and what
	// the game's own checks answer for up to three colonists with hauling enabled (table = the first of them).
	// It calls HaulAIUtility.HaulToStorageJob like a work search does, so it costs about one failed haul search per
	// colonist per report and nothing in between.
	static class HaulListProbe
	{
		sealed class Row
		{
			public int count, loose, ownRefuses, job, noJob, cannotHaul, noDestNoPawn, higherAccepts, findFails, killedAfterFind, nonSlotDest;
			public string sample;
		}

		static int ticksSeen;

		internal static void Init(Harmony harmony)
		{
			harmony.Patch(AccessTools.Method(typeof(TickManager), nameof(TickManager.DoSingleTick)), postfix: new HarmonyMethod(typeof(HaulListProbe), nameof(Tick)));
			Log.Message("[Harmony3StrictCompat] haul list probe on: reports 600 and 4200 ticks after startup (remove ticktrace.on from the mod folder to turn off)");
		}

		static void Tick()
		{
			int n = ++ticksSeen;
			if (n != 600 && n != 4200) return;
			try
			{
				foreach (var map in Find.Maps)
					if (map.IsPlayerHome) Report(map);
			}
			catch (Exception e) { Log.Warning($"[Harmony3StrictCompat] haul list probe failed: {e}"); }
		}

		static string Name(IHaulDestination dest) =>
			dest == null ? "none" : dest is ISlotGroupParent parent ? $"{parent.SlotYielderLabel()} [{dest.GetStoreSettings()?.Priority}]" : $"{dest} (no cells)";

		static void Report(Map map)
		{
			long start = System.Diagnostics.Stopwatch.GetTimestamp();
			var things = map.listerHaulables.ThingsPotentiallyNeedingHauling().ToList();
			var haulers = map.mapPawns.FreeColonistsSpawned
				.Where(p => !p.Downed && p.workSettings != null && p.workSettings.WorkIsActive(WorkTypeDefOf.Hauling)).Take(3).ToList();
			var groups = map.haulDestinationManager.AllGroupsListInPriorityOrder;
			var rows = new Dictionary<ThingDef, Row>();
			var perPawn = new int[haulers.Count, 3]; // job, no job, cannot haul
			foreach (var t in things)
			{
				if (!rows.TryGetValue(t.def, out var r)) rows[t.def] = r = new Row();
				r.count++;
				var own = t.GetSlotGroup();
				if (own == null) r.loose++;
				else if (!own.parent.Accepts(t)) r.ownRefuses++;
				var cur = StoreUtility.CurrentStoragePriorityOf(t);
				// The test that keeps the thing on the list: a better place exists when no pawn is asked.
				bool free = StoreUtility.TryFindBestBetterStorageFor(t, null, map, cur, Faction.OfPlayer, out var freeCell, out var freeDest, false);
				if (!free) r.noDestNoPawn++;
				else if (freeDest is not ISlotGroupParent) r.nonSlotDest++;
				foreach (var g in groups)
					if (g.Settings.Priority > cur && g.parent.Accepts(t)) { r.higherAccepts++; break; }
				for (int i = 0; i < haulers.Count; i++)
				{
					int outcome = !HaulAIUtility.PawnCanAutomaticallyHaulFast(haulers[i], t, false) ? 2
						: HaulAIUtility.HaulToStorageJob(haulers[i], t, false) != null ? 0 : 1;
					perPawn[i, outcome]++;
					if (i != 0) continue;
					if (outcome == 0) r.job++;
					else if (outcome == 2) r.cannotHaul++;
					else
					{
						r.noJob++;
						// Same search the job builder runs, with the pawn: no place found, or found and the job dropped after.
						bool found = StoreUtility.TryFindBestBetterStorageFor(t, haulers[0], map, cur, Faction.OfPlayer, out var cell, out var dest, true);
						if (found) r.killedAfterFind++; else r.findFails++;
						r.sample ??= $"x{t.stackCount} at {t.Position} in {(own == null ? "no storage" : Name(own.parent))}; without pawn: {(free ? $"{Name(freeDest)} {freeCell}" : "none")}; with pawn: {(found ? $"{Name(dest)} {cell}" : "none")}";
					}
				}
			}
			var sb = new StringBuilder($"[Harmony3StrictCompat] haul list probe, {map}: {things.Count} listed things of {rows.Count} kinds, {groups.Count} storage groups");
			for (int i = 0; i < haulers.Count; i++)
				sb.Append($"\n  {haulers[i].LabelShort}: job on {perPawn[i, 0]}, no job on {perPawn[i, 1]}, cannot haul (reserved, unreachable, forbidden) {perPawn[i, 2]}");
			sb.Append($"\n  no job for {haulers.FirstOrDefault()?.LabelShort}: search with pawn finds no place {rows.Values.Sum(r => r.findFails)}, place found but job dropped afterwards {rows.Values.Sum(r => r.killedAfterFind)}; place without pawn is not a cell storage for {rows.Values.Sum(r => r.nonSlotDest)}");
			sb.Append("\n  count  loose  ownRefuses  noDestWithoutPawn  higherAccepts  job  noJob  findFails  droppedAfterFind  cannotHaul  def | one no-job example");
			foreach (var kv in rows.OrderByDescending(kv => kv.Value.noJob + kv.Value.cannotHaul).ThenByDescending(kv => kv.Value.count).Take(30))
			{
				var r = kv.Value;
				sb.Append($"\n  {r.count,5}  {r.loose,5}  {r.ownRefuses,10}  {r.noDestNoPawn,17}  {r.higherAccepts,13}  {r.job,3}  {r.noJob,5}  {r.findFails,9}  {r.killedAfterFind,16}  {r.cannotHaul,10}  {kv.Key.defName} | {r.sample}");
			}
			sb.Append($"\n  this walk took {(System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency:F1} ms");
			Log.Message(sb.ToString());
		}
	}

	// ---- Diagnostic: which work givers pay for the work search and its reachability checks ---------------------
	// Off unless "ticktrace.on" in the mod folder contains the word "reach" at startup (it then replaces the tick
	// timing above). Sampling profile 2026-11-22: JobGiver_Work is 12 s of 3 minutes and 8 s of that is
	// Reachability.CanReach, but a sample cannot say for which work giver: the scanner is not on the stack while
	// GenClosest asks CanReach for each candidate.
	// JobGiver_Work asks PawnCanUseWorkGiver once at the start of every work giver's turn, so that call marks
	// whose turn it is. Counted per work giver, colonists and mechs apart: turns, stopwatch time of the whole
	// turn, CanReach calls and their time, region floods (CheckRegionBasedReachability, i.e. cache misses) and
	// regions opened per flood. After every 3600 ticks, three times per session, one log entry lists the 25
	// costliest. State is per thread, totals are merged under a lock, in case a work search runs off the main
	// thread. Each CanReach call inside a work search costs about 60 ns extra while the probe is on.
	// Each report ends with one line on the stacks HaulMerge searches (see MergeList).
	static class ReachProbe
	{
		sealed class Stat
		{
			public long ticks, reachTicks, regions;
			public int turns, reachCalls, floods;
		}

		static readonly Dictionary<(WorkGiverDef, bool), Stat> stats = new();
		static readonly long[] searchTicks = new long[2];
		static readonly int[] searches = new int[2];
		static readonly AccessTools.FieldRef<Reachability, int> regionsOpened = AccessTools.FieldRefAccess<Reachability, int>("numRegionsOpened");
		static int ticksSeen, reportsLeft = 3;

		[ThreadStatic] static bool inWork, mech;
		[ThreadStatic] static WorkGiverDef giver;
		[ThreadStatic] static long searchStart, turnStart, reachTicks, regions;
		[ThreadStatic] static int depth, reachCalls, floods;

		internal static void Init(Harmony harmony)
		{
			var me = typeof(ReachProbe);
			harmony.Patch(AccessTools.Method(typeof(JobGiver_Work), nameof(JobGiver_Work.TryIssueJobPackage)),
				prefix: new HarmonyMethod(me, nameof(Begin)), finalizer: new HarmonyMethod(me, nameof(End)));
			harmony.Patch(AccessTools.Method(typeof(JobGiver_Work), "PawnCanUseWorkGiver"), prefix: new HarmonyMethod(me, nameof(Turn)));
			harmony.Patch(AccessTools.Method(typeof(Reachability), nameof(Reachability.CanReach),
					[typeof(IntVec3), typeof(LocalTargetInfo), typeof(PathEndMode), typeof(TraverseParms)]),
				prefix: new HarmonyMethod(me, nameof(ReachIn)), postfix: new HarmonyMethod(me, nameof(ReachOut)));
			harmony.Patch(AccessTools.Method(typeof(Reachability), "CheckRegionBasedReachability"), postfix: new HarmonyMethod(me, nameof(Flood)));
			harmony.Patch(AccessTools.Method(typeof(TickManager), nameof(TickManager.DoSingleTick)), postfix: new HarmonyMethod(me, nameof(Report)));
			Log.Message("[Harmony3StrictCompat] reach probe on: work search counted per work giver (remove ticktrace.on from the mod folder to turn off)");
		}

		static void Begin(Pawn pawn)
		{
			if (inWork || reportsLeft <= 0) return;
			inWork = true;
			mech = pawn.RaceProps.IsMechanoid;
			giver = null;
			depth = 0;
			searchStart = turnStart = System.Diagnostics.Stopwatch.GetTimestamp();
		}

		static void Turn(WorkGiver giver)
		{
			if (!inWork) return;
			CloseTurn();
			ReachProbe.giver = giver.def;
		}

		static void End()
		{
			if (!inWork) return;
			CloseTurn();
			inWork = false;
			lock (stats)
			{
				searches[mech ? 1 : 0]++;
				searchTicks[mech ? 1 : 0] += System.Diagnostics.Stopwatch.GetTimestamp() - searchStart;
			}
		}

		// Books the turn that just ended (giver null = the part of the search before the first work giver).
		static void CloseTurn()
		{
			long now = System.Diagnostics.Stopwatch.GetTimestamp();
			lock (stats)
			{
				if (!stats.TryGetValue((giver, mech), out var s)) stats[(giver, mech)] = s = new Stat();
				s.turns++;
				s.ticks += now - turnStart;
				s.reachCalls += reachCalls;
				s.reachTicks += reachTicks;
				s.floods += floods;
				s.regions += regions;
			}
			turnStart = now;
			reachCalls = floods = 0;
			reachTicks = regions = 0;
		}

		// CanReach calls itself for the "pass destroyable things" modes: only the outermost call is timed.
		static void ReachIn(out long __state) => __state = inWork && depth++ == 0 ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;

		static void ReachOut(long __state)
		{
			if (!inWork || depth == 0) return;
			if (--depth != 0 || __state == 0) return;
			reachTicks += System.Diagnostics.Stopwatch.GetTimestamp() - __state;
			reachCalls++;
		}

		static void Flood(Reachability __instance)
		{
			if (!inWork) return;
			floods++;
			regions += regionsOpened(__instance);
		}

		static void Report()
		{
			if (reportsLeft <= 0 || ++ticksSeen < 3600) return;
			double ms = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
			var sb = new StringBuilder();
			lock (stats)
			{
				sb.Append($"[Harmony3StrictCompat] reach probe over {ticksSeen} ticks: colonist work searches {searches[0]} ({searchTicks[0] * ms:F0} ms), mech work searches {searches[1]} ({searchTicks[1] * ms:F0} ms)");
				sb.Append("\n   turn ms    turns  reach calls  reach ms   floods  regions/flood  who       work giver");
				foreach (var kv in stats.OrderByDescending(kv => kv.Value.ticks).Take(25))
				{
					var s = kv.Value;
					sb.Append($"\n  {s.ticks * ms,8:F1} {s.turns,8} {s.reachCalls,12} {s.reachTicks * ms,9:F1} {s.floods,8} {(s.floods > 0 ? (double)s.regions / s.floods : 0),14:F0}  {(kv.Key.Item2 ? "mech    " : "colonist")}  {kv.Key.Item1?.defName ?? "(before the first work giver)"}");
				}
				stats.Clear();
				Array.Clear(searches, 0, 2);
				Array.Clear(searchTicks, 0, 2);
			}
			MergeList(sb, ms);
			Log.Message(sb.ToString());
			ticksSeen = 0;
			reportsLeft--;
		}

		// What HaulMerge searches at this moment: the game's list of stacks in storage below their def's stack
		// limit, split by the tests of WorkGiver_Merge.JobOnThing that do not depend on the pawn.
		static void MergeList(StringBuilder sb, double ms)
		{
			int listed = 0, wrongStorage = 0, alone = 0, refused = 0, mergeable = 0;
			long start = System.Diagnostics.Stopwatch.GetTimestamp();
			foreach (var map in Find.Maps)
			{
				var list = map.listerMergeables.ThingsPotentiallyNeedingMerging();
				listed += list.Count;
				for (int i = 0; i < list.Count; i++)
				{
					var t = list[i];
					ISlotGroup group = t.GetSlotGroup();
					if (group == null || !t.IsInValidStorage()) { wrongStorage++; continue; }
					ISlotGroup linked = group.StorageGroup;
					bool partner = false, accepted = false;
					foreach (var held in (linked ?? group).HeldThings)
					{
						if (held == t || !held.CanStackWith(t) || held.stackCount < t.stackCount || held.stackCount >= held.def.stackLimit) continue;
						partner = true;
						if (held.Position.IsValidStorageFor(map, t)) { accepted = true; break; }
					}
					if (accepted) mergeable++;
					else if (partner) refused++;
					else alone++;
				}
			}
			sb.Append($"\n  merge list now: {listed} stacks below their stack limit in storage; {wrongStorage} in storage that does not accept them, {alone} with no bigger-or-equal partial stack of their kind in their storage group, {refused} whose partner's cell takes no more (storage cap), {mergeable} mergeable; this walk took {(System.Diagnostics.Stopwatch.GetTimestamp() - start) * ms:F2} ms");
		}
	}

	// ---- Vanilla: one region flood per pawn and room instead of one per destination room (personal tweak) -------
	// Reach probe 2026-11-22: work searches cost 0.4 ms of a 3.6 ms tick and at least 40% of that is
	// Reachability.CanReach. A work giver's global search asks CanReach for every candidate (Refuel: 200 things,
	// every DoBills giver: all 240 bill benches). The game's cache stores one answer per (start district,
	// destination district, traverse parameters), and every miss floods the region graph from the pawn until it
	// meets the destination: 420-710 regions per flood, 30 and more floods in one Refuel turn, because each
	// destination room is asked separately and each room the pawn stands in starts over.
	// A flood that runs to the end has already seen everything reachable from there. On a cache miss with one
	// starting region the flood now always runs to the end and the districts it reached are kept per (pawn,
	// start district, traverse parameters). Later misses from the same place are answered from that list, and
	// the same entry the game would have written goes into its own cache. A district is reached as a whole or
	// not at all (the game's cache already assumes that: door, fence and danger tests are per district).
	// The lists are dropped whenever the game drops its cache (everything, one pawn, pawns hostile to a door)
	// and a list older than 600 ticks is not used, because door locks, temperature danger and the pawn's own
	// room change what a flood finds without clearing anything; the game's cached answers have the same blind
	// spot, one room pair at a time. The first 5000 answers from a list are checked against the game's own
	// flood: differences are logged, and above 0.2% the memo switches itself off for the session.
	// Left to the game: searches with more than one starting region (pawn on an impassable cell) and the two
	// traverse modes its cache does not serve.
	static class ReachFloodMemo
	{
		const int MaxAgeTicks = 600, MaxRecords = 8192, ShadowAnswers = 5000;

		readonly struct Key : IEquatable<Key>
		{
			readonly int district;
			readonly TraverseParms parms;
			public Key(int district, TraverseParms parms) { this.district = district; this.parms = parms; }
			public bool Equals(Key other) => district == other.district && parms == other.parms;
			public override bool Equals(object obj) => obj is Key other && Equals(other);
			public override int GetHashCode() => Gen.HashCombineInt(parms.GetHashCode(), district);
		}

		sealed class Record
		{
			public int[] reached;   // district IDs, sorted
			public int tick;
		}

		sealed class Table
		{
			public readonly Dictionary<Thing, Dictionary<Key, Record>> byPawn = new();
			public readonly Dictionary<Key, Record> noPawn = new();
			public int count;

			public Dictionary<Key, Record> For(Pawn pawn)
			{
				if (pawn == null) return noPawn;
				if (!byPawn.TryGetValue(pawn, out var records)) byPawn[pawn] = records = new();
				return records;
			}

			public void Clear()
			{
				byPawn.Clear();
				noPawn.Clear();
				count = 0;
			}
		}

		static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ReachabilityCache, Table> tables = new();
		static readonly AccessTools.FieldRef<Reachability, ReachabilityCache> cacheOf = AccessTools.FieldRefAccess<Reachability, ReachabilityCache>("cache");
		static readonly AccessTools.FieldRef<Reachability, Queue<Region>> openQueue = AccessTools.FieldRefAccess<Reachability, Queue<Region>>("openQueue");
		static readonly AccessTools.FieldRef<Reachability, List<Region>> startingRegions = AccessTools.FieldRefAccess<Reachability, List<Region>>("startingRegions");
		static readonly AccessTools.FieldRef<Reachability, List<Region>> destRegions = AccessTools.FieldRefAccess<Reachability, List<Region>>("destRegions");
		static readonly AccessTools.FieldRef<Reachability, uint> reachedIndex = AccessTools.FieldRefAccess<Reachability, uint>("reachedIndex");
		static readonly AccessTools.FieldRef<Reachability, int> numRegionsOpened = AccessTools.FieldRefAccess<Reachability, int>("numRegionsOpened");
		static Func<Reachability, TraverseParms, bool> gameFlood;
		[ThreadStatic] static bool inShadow;
		[ThreadStatic] static List<int> ids;
		[ThreadStatic] static List<Thing> gone;
		static int floods, answers, shadowed, differed;
		static bool off, reported;

		internal static void Init(Harmony harmony)
		{
			var flood = Harmony3StrictCompatMod.Target("Verse.Reachability:CheckRegionBasedReachability");
			if (flood == null || Harmony3StrictCompatMod.Target("Verse.Reachability:QueueNewOpenRegion") == null
				|| Harmony3StrictCompatMod.Target("Verse.Reachability:CanReach",
					args: [typeof(IntVec3), typeof(LocalTargetInfo), typeof(PathEndMode), typeof(TraverseParms)]) == null) return;
			var me = typeof(ReachFloodMemo);
			// Made before patching; a call still goes through the patched method, where inShadow lets the game's body run.
			gameFlood = AccessTools.MethodDelegate<Func<Reachability, TraverseParms, bool>>(flood);
			harmony.Patch(flood, prefix: new HarmonyMethod(me, nameof(Flood)));
			harmony.Patch(AccessTools.Method(typeof(Reachability), nameof(Reachability.ClearCache)), postfix: new HarmonyMethod(me, nameof(Cleared)));
			harmony.Patch(AccessTools.Method(typeof(Reachability), nameof(Reachability.ClearCacheFor)), postfix: new HarmonyMethod(me, nameof(ClearedFor)));
			harmony.Patch(AccessTools.Method(typeof(Reachability), nameof(Reachability.ClearCacheForHostile)), postfix: new HarmonyMethod(me, nameof(ClearedForHostile)));
		}

		static bool Flood(Reachability __instance, TraverseParms traverseParams, ref bool __result)
		{
			// Main thread only: WOWGAG's workers flood on per-thread copies with their own region marks.
			if (inShadow || off || !UnityData.IsInMainThread || traverseParams.mode == TraverseMode.PassAllDestroyableThingsNotWater
				|| traverseParams.mode == TraverseMode.NoPassClosedDoorsOrWater) return true;
			var starts = startingRegions(__instance);
			if (starts.Count != 1 || starts[0].District is not { } from) return true;
			var dests = destRegions(__instance);
			var cache = cacheOf(__instance);
			var table = tables.GetOrCreateValue(cache);
			lock (table)
			{
				int now = Find.TickManager.TicksGame;
				var key = new Key(from.ID, traverseParams);
				var records = table.For(traverseParams.pawn);
				if (records.TryGetValue(key, out var record) && (uint)(now - record.tick) < MaxAgeTicks)
				{
					Region found = null;
					for (int i = 0; i < dests.Count && found == null; i++)
						if (dests[i].District is { } district && Array.BinarySearch(record.reached, district.ID) >= 0) found = dests[i];
					if (shadowed < ShadowAnswers)
					{
						// The start region is still queued and marked, exactly what the game's flood expects.
						inShadow = true;
						try { __result = gameFlood(__instance, traverseParams); }
						finally { inShadow = false; }
						Compare(found != null, __result, traverseParams, from, now - record.tick);
						return false;
					}
					answers++;
					Book(cache, from, dests, found, traverseParams);
					__result = found != null;
					Report();
					return false;
				}

				// The game's flood, minus the early return at the destination.
				var list = ids ??= new List<int>();
				list.Clear();
				list.Add(from.ID);
				var queue = openQueue(__instance);
				uint mark = reachedIndex(__instance);
				ref int opened = ref numRegionsOpened(__instance);
				while (queue.Count > 0)
				{
					var links = queue.Dequeue().links;
					for (int i = 0; i < links.Count; i++)
						for (int j = 0; j < 2; j++)
						{
							var next = links[i].regions[j];
							if (next == null || next.reachedIndex == mark || !next.type.Passable() || !next.Allows(traverseParams, isDestination: false)) continue;
							queue.Enqueue(next);
							next.reachedIndex = mark;
							opened++;
							if (next.District is { } district) list.Add(district.ID);
						}
				}
				list.Sort();
				int n = 0;
				for (int i = 0; i < list.Count; i++)
					if (i == 0 || list[i] != list[i - 1]) list[n++] = list[i];
				var reached = new int[n];
				list.CopyTo(0, reached, 0, n);

				if (record == null)
				{
					if (table.count >= MaxRecords)
					{
						table.Clear();
						records = table.For(traverseParams.pawn);
					}
					table.count++;
				}
				records[key] = new Record { reached = reached, tick = now };

				Region hit = null;
				for (int i = 0; i < dests.Count && hit == null; i++)
					if (dests[i].reachedIndex == mark) hit = dests[i];
				floods++;
				Book(cache, from, dests, hit, traverseParams);
				__result = hit != null;
				Report();
				return false;
			}
		}

		// The entries the game's flood writes: the found pair as reachable, or every asked pair as unreachable.
		static void Book(ReachabilityCache cache, District from, List<Region> dests, Region found, TraverseParms parms)
		{
			if (found != null)
			{
				if (found.District is { } to) cache.AddCachedResult(from, to, parms, reachable: true);
				return;
			}
			for (int i = 0; i < dests.Count; i++)
				if (dests[i].District is { } to) cache.AddCachedResult(from, to, parms, reachable: false);
		}

		static void Compare(bool memo, bool game, TraverseParms parms, District from, int age)
		{
			shadowed++;
			if (memo != game && ++differed <= 5)
				Log.Warning($"[Harmony3StrictCompat] Reach flood memo differs from the game's flood: memo {memo}, game {game}, pawn {parms.pawn.ToStringSafe()}, mode {parms.mode}, max danger {parms.maxDanger}, from district {from.ID}, list {age} ticks old");
			if (shadowed != ShadowAnswers) return;
			off = differed * 500 > shadowed;
			if (off) Log.Error($"[Harmony3StrictCompat] Reach flood memo switched off: {differed} of {shadowed} checked answers differed from the game's flood");
			else Log.Message($"[Harmony3StrictCompat] Reach flood memo check: {differed} of {shadowed} answers differed from the game's flood, memo stays on");
		}

		static void Report()
		{
			if (reported || floods + answers < 50000) return;
			reported = true;
			Log.Message($"[Harmony3StrictCompat] Reach flood memo: {floods} floods, {answers} answers without a flood");
		}

		static void Cleared(Reachability __instance)
		{
			if (tables.TryGetValue(cacheOf(__instance), out var table))
				lock (table) table.Clear();
		}

		static void ClearedFor(Reachability __instance, Pawn pawn)
		{
			if (pawn == null || !tables.TryGetValue(cacheOf(__instance), out var table)) return;
			lock (table)
				if (table.byPawn.Remove(pawn, out var records)) table.count -= records.Count;
		}

		// Same rule and same per-tick hostility memo as the game's own cache clearing (TickHotPaths).
		static void ClearedForHostile(Reachability __instance, Thing hostileTo)
		{
			if (!tables.TryGetValue(cacheOf(__instance), out var table)) return;
			lock (table)
			{
				if (table.byPawn.Count == 0) return;
				var list = gone ??= new List<Thing>();
				list.Clear();
				foreach (var pawn in table.byPawn.Keys)
					if (TickHotPaths.Hostile(pawn, hostileTo)) list.Add(pawn);
				for (int i = 0; i < list.Count; i++)
					if (table.byPawn.Remove(list[i], out var records)) table.count -= records.Count;
				list.Clear();
			}
		}
	}

	// ---- Two mod work givers that walk every colony building on each turn --------------------------------------
	// Reach probe 2026-11-22: about 1 ms per turn each, without a single reachability call, together a tenth of
	// all work search time.
	// Hospitality: Casino and Vending Machines, VendingMachineJobHelper.GetActiveVendingMachines (same code in
	// both): filters every colony building through IsVendingMachine. Prefix: only the player's things of defs
	// that carry the mod's vending comp go through the mod's own IsVendingMachine. Same machines; the list is
	// ordered by def instead of by building order, which only decides between two machines at exactly the same
	// distance from the pawn.
	// It rests on comps coming from the def's comp list, as these mods' comps do.
	// Fortified Features Framework, WorkGiver_AssembleBallisticSilo.PotentialWorkThingsGlobal: asks every colony
	// building for its ballistic launcher comp, on each work turn and (profile 2026-12-09) for every pawn and
	// clicked thing of a right-click menu: half of a 1.7 s click. Prefix: with nothing of a def that carries
	// that comp on the map the answer is the empty list the walk would give; otherwise the original runs.
	// ponytail: a map that has a silo still walks every building; list the silo defs' things like the vending
	// machines above if that shows in a profile.
	static class ModWorkGiverScans
	{
		sealed class Vending
		{
			public Type comp;
			public Func<Building, bool> isMachine;
		}

		static readonly Dictionary<Type, ThingDef[]> defsWithComp = new();
		static readonly Dictionary<Type, Vending> vending = new();
		static int listCalls, listCandidates, siloCalls, siloSkips;
		static bool listReported;
		static Type siloComp;

		internal static void Init(Harmony harmony)
		{
			var me = typeof(ModWorkGiverScans);
			foreach (var mod in new[] { "HospitalityCasino", "VendingMachines" })
			{
				if (Harmony3StrictCompatMod.Target($"{mod}.VendingMachineJobHelper:GetActiveVendingMachines") is not { } list) continue;
				var comp = AccessTools.TypeByName($"{mod}.CompVendingMachine");
				var isMachine = AccessTools.Method(list.DeclaringType, "IsVendingMachine", [typeof(Building)]);
				if (comp == null || isMachine == null)
				{
					Log.Error($"[Harmony3StrictCompat] {mod}.CompVendingMachine or VendingMachineJobHelper.IsVendingMachine no longer exists: its mod updated, remove or redo this fix");
					continue;
				}
				vending[list.DeclaringType] = new Vending { comp = comp, isMachine = AccessTools.MethodDelegate<Func<Building, bool>>(isMachine) };
				harmony.Patch(list, prefix: new HarmonyMethod(me, nameof(ActiveMachines)));
			}
			if (Harmony3StrictCompatMod.Target("Fortified.WorkGiver_AssembleBallisticSilo:PotentialWorkThingsGlobal") is { } silos
				&& Harmony3StrictCompatMod.Target("Fortified.WorkGiver_AssembleBallisticSilo+<PotentialWorkThingsGlobal>d__2:MoveNext") != null)
			{
				siloComp = AccessTools.TypeByName("Fortified.CompMissileLauncher_Ballistic");
				if (siloComp == null) Log.Error("[Harmony3StrictCompat] Fortified.CompMissileLauncher_Ballistic no longer exists: its mod updated, remove or redo this fix");
				else harmony.Patch(silos, prefix: new HarmonyMethod(me, nameof(NoSiloOnMap)));
			}
		}

		static bool NoSiloOnMap(Pawn pawn, ref IEnumerable<Thing> __result)
		{
			if (++siloCalls == 300)
				Log.Message($"[Harmony3StrictCompat] Missile silo scan: {siloSkips} of 300 scans answered without asking every colony building (no silo on the map)");
			var lister = pawn.Map.listerThings;
			foreach (var def in DefsWith(siloComp))
				if (lister.ThingsOfDef(def).Count > 0) return true;
			siloSkips++;
			__result = Enumerable.Empty<Thing>();
			return false;
		}

		// Defs whose comp list holds this comp class or a subclass. Asked in a running game only, so defs are final.
		static ThingDef[] DefsWith(Type compClass)
		{
			lock (defsWithComp)
			{
				if (!defsWithComp.TryGetValue(compClass, out var defs))
					defsWithComp[compClass] = defs = DefDatabase<ThingDef>.AllDefsListForReading
						.Where(d => d.comps != null && d.comps.Any(c => c.compClass != null && compClass.IsAssignableFrom(c.compClass))).ToArray();
				return defs;
			}
		}

		static bool ActiveMachines(Map map, ref List<Building> __result, MethodBase __originalMethod)
		{
			if (!vending.TryGetValue(__originalMethod.DeclaringType, out var mod)) return true;
			var machines = new List<Building>();
			var lister = map.listerThings;
			var player = Faction.OfPlayer;
			foreach (var def in DefsWith(mod.comp))
			{
				var things = lister.ThingsOfDef(def);
				listCandidates += things.Count;
				for (int i = 0; i < things.Count; i++)
					if (things[i] is Building building && building.Faction == player && mod.isMachine(building)) machines.Add(building);
			}
			if (!listReported && ++listCalls >= 300)
			{
				listReported = true;
				Log.Message($"[Harmony3StrictCompat] Vending machine listing: {listCalls} turns looked at {listCandidates} machines instead of every colony building ({map.listerBuildings.allBuildingsColonist.Count} here)");
			}
			__result = machines;
			return false;
		}
	}

	// ---- Vanilla: three work searches that look at everything before the cheap test (personal tweak) ----------
	// Reach probe 2026-11-22, with the reach flood memo active.
	// HaulAIUtility.FindFixedIngredientCount: walks every reachable region and every haulable thing in it until
	// it has found the wanted count of one def. Vanilla Recycling Expanded's alloy splitter asks it on every
	// work turn for each splitter that is at most half full; with no loose alloypack on the map (the save had 4
	// splitters holding 5, 5, 7 and 8 of 10, and none outside them) each call walks the map for an empty list:
	// 0.9 ms per turn, 50-70 ms per 3600 ticks. Prefix: when no thing of that def is spawned on the map the
	// answer is the empty list the walk would return; otherwise the original runs.
	// WorkGiver_DoBill with more than one bench def (DoBillsCook, ButcherFlesh, Smelter, ...): the game only
	// narrows the candidate list when the work giver names exactly one def, so its global search gets every
	// thing whose def has recipes (251 on that map: about 190 pawns, animals included, plus every bench) and
	// GenClosest asks Reachability.CanReach for each before the work giver's own JobOnThing looks at the def.
	// JobGiver_Work passes a non-null PotentialWorkThingsGlobal as the global search set, so a postfix on
	// that (the scanner base returns null) hands back the things that pass the work giver's own
	// ThingIsUsableBillGiver, in the game's list order. JobOnThing refuses everything else on its first line,
	// so the same thing wins. Only for the exact class WorkGiver_DoBill: a subclass may accept other things.
	// A mod patch on JobOnThing that hands out a job for a thing ThingIsUsableBillGiver refuses would no
	// longer be reached by the global search (the nearby region search is untouched).
	// WorkGiver_Merge: searches every stack in storage that is below its def's stack limit (362-368 on that
	// map), each reach-checked and then run through JobOnThing, on every turn of every hauler. The probe's
	// merge line: 329-332 of them have no partial stack of their kind in their storage group, 29-30 have one
	// whose cell takes no more (a storage cap), 1-9 can merge. Postfix on its PotentialWorkThingsGlobal: only
	// the stacks for which JobOnThing's partner tests that do not depend on the pawn can pass (another stack in
	// the same storage group that stacks with it, is at least as big, below the limit, in a cell that is valid
	// storage for it). Worked out anew on every turn, so nothing is stale; every pawn test stays with the game.
	// A right-click order (FloatMenuMakerMap.makingFor set) gets the game's full list: forced merging drops
	// the "at least as big" rule.
	static class VanillaWorkSearchScans
	{
		static int ingredientCalls, ingredientSkips, benchTurns, benchListed, mergeTurns, mergeListed, mergeKept;
		static bool ingredientReported, benchReported, mergeReported;
		[ThreadStatic] static Dictionary<(ISlotGroup, ThingDef), List<Thing>> partialStacks;
		[ThreadStatic] static HashSet<ISlotGroup> groupsSeen;

		internal static void Init(Harmony harmony)
		{
			var me = typeof(VanillaWorkSearchScans);
			if (Harmony3StrictCompatMod.Target("Verse.AI.HaulAIUtility:FindFixedIngredientCount") is { } find)
				harmony.Patch(find, prefix: new HarmonyMethod(me, nameof(NoneOnMap)));
			// JobOnThing is only fingerprinted: the partner tests below are copied from it.
			if (Harmony3StrictCompatMod.Target("RimWorld.WorkGiver_Merge:PotentialWorkThingsGlobal") is { } mergeables
				&& Harmony3StrictCompatMod.Target("RimWorld.WorkGiver_Merge:JobOnThing") != null)
				harmony.Patch(mergeables, postfix: new HarmonyMethod(me, nameof(MergeablesWithPartner)));
			// The bench list rests on how these three use it; a changed fingerprint on any of them is the cue to re-read.
			var things = Harmony3StrictCompatMod.Target("RimWorld.WorkGiver_Scanner:PotentialWorkThingsGlobal");
			if (things == null || Harmony3StrictCompatMod.doBillJobOnThing == null
				|| Harmony3StrictCompatMod.Target("RimWorld.JobGiver_Work:TryIssueJobPackage") == null
				|| Harmony3StrictCompatMod.Target("Verse.GenClosest:ClosestThingReachable") == null) return;
			harmony.Patch(things, postfix: new HarmonyMethod(me, nameof(OwnBenchesOnly)));
		}

		static bool NoneOnMap(Pawn pawn, ThingDef def, ref List<Thing> __result)
		{
			bool none = pawn.Map.listerThings.ThingsOfDef(def).Count == 0;
			ingredientCalls++;
			if (none) ingredientSkips++;
			if (!ingredientReported && ingredientCalls >= 300)
			{
				ingredientReported = true;
				Log.Message($"[Harmony3StrictCompat] Ingredient search: {ingredientSkips} of {ingredientCalls} searches answered without walking the map (nothing of that def on it)");
			}
			if (!none) return true;
			__result = new List<Thing>();
			return false;
		}

		static void OwnBenchesOnly(WorkGiver_Scanner __instance, Pawn pawn, ref IEnumerable<Thing> __result)
		{
			if (__result != null || __instance.GetType() != typeof(WorkGiver_DoBill)) return;
			var giver = (WorkGiver_DoBill)__instance;
			if (giver.def.fixedBillGiverDefs is { Count: 1 }) return;   // the game already asks for that one def
			var all = pawn.Map.listerThings.ThingsInGroup(ThingRequestGroup.PotentialBillGiver);
			var own = new List<Thing>();
			for (int i = 0; i < all.Count; i++)
				if (giver.ThingIsUsableBillGiver(all[i])) own.Add(all[i]);
			__result = own;
			benchListed += own.Count;
			if (!benchReported && ++benchTurns >= 300)
			{
				benchReported = true;
				Log.Message($"[Harmony3StrictCompat] Bill bench listing: {benchTurns} work turns searched {benchListed} bill givers of their own instead of all {all.Count} on the map each");
			}
		}

		// ponytail: the partial stacks of every storage group are bucketed anew on each turn (one pass over the
		// things held in storage). If the probe shows that pass matters, keep the result per map for some ticks
		// and drop entries that left storage before handing it out (JobOnThing assumes a spawned thing in a
		// slot group).
		static void MergeablesWithPartner(Pawn pawn, ref IEnumerable<Thing> __result)
		{
			if (FloatMenuMakerMap.makingFor != null || __result is not List<Thing> listed) return;
			var map = pawn.Map;
			var partials = partialStacks ??= new();
			var seen = groupsSeen ??= new();
			partials.Clear();
			seen.Clear();
			var kept = new List<Thing>();
			for (int i = 0; i < listed.Count; i++)
			{
				var t = listed[i];
				ISlotGroup group = t.GetSlotGroup();
				if (group == null) { kept.Add(t); continue; }   // not what the game's list promises: left to the game
				ISlotGroup linked = group.StorageGroup;
				group = linked ?? group;
				if (seen.Add(group))
					foreach (var held in group.HeldThings)
					{
						if (held.stackCount >= held.def.stackLimit) continue;
						if (!partials.TryGetValue((group, held.def), out var stacks)) partials[(group, held.def)] = stacks = new List<Thing>();
						stacks.Add(held);
					}
				if (!partials.TryGetValue((group, t.def), out var same)) continue;
				for (int j = 0; j < same.Count; j++)
				{
					var other = same[j];
					if (other == t || other.stackCount < t.stackCount || !other.CanStackWith(t) || !other.Position.IsValidStorageFor(map, t)) continue;
					kept.Add(t);
					break;
				}
			}
			partials.Clear();
			seen.Clear();
			__result = kept;
			mergeListed += listed.Count;
			mergeKept += kept.Count;
			if (!mergeReported && ++mergeTurns >= 100)
			{
				mergeReported = true;
				Log.Message($"[Harmony3StrictCompat] Merge search: {mergeTurns} work turns searched {mergeKept} stacks that have a possible partner instead of {mergeListed} listed");
			}
		}
	}

	// ---- Right-click menu with no pawn selected: built once, each work giver list walked once ------------------
	// Sampling profile 2026-12-09 (game paused, 32 colonists, about 20,000 colony buildings, right-click on a cell
	// holding 11 filth things, nothing selected): 1.7 s per click, all of it Reverse Commands building the vanilla
	// order menu for every colonist. Where it went, and what each patch does:
	// - Reverse Commands builds the whole thing twice per click: its MainTabsRoot.HandleLowPriorityShortcuts
	//   prefix asks Tools.GetPawnActions only to see whether there is any option, then its
	//   Selector.HandleMapClicks prefix asks again for the menu. UIRoot_Play runs the two back to back in one
	//   event. The first answer is kept and handed to the next call in the same frame at the same mouse position,
	//   once.
	// - Vanilla FloatMenuOptionProvider_WorkGivers.ScannerShouldSkip asks, for every work giver and every clicked
	//   thing, whether the thing is in the work giver's PotentialWorkThingsGlobal list, and walks the list each
	//   time (80% of the click). Within one FloatMenuMakerMap.GetOptions call the list of a work giver for a pawn
	//   is now walked once and kept as a set; "not in the list" is answered from the set, and for a thing that is
	//   in it the game's own code runs. Last priority, so Achtung's prefix on the same method still decides first.
	// - Hauler's Dream's prefix on GetWorkGiverOption asks "can this pawn haul" before it looks at the work
	//   giver, for every work giver, and Achtung's postfix on Pawn.GetDisabledWorkTypes copies the list on every
	//   such question (12% of the click). The prefix only ever acts for WorkGiver_LoadTransporters and
	//   WorkGiver_HaulToPortal and lets everything else through, so for other work givers it is answered
	//   "run the original" without running it.
	// - For the clicked cell itself every WorkGiver_Grower walks all cells of all growing zones per pawn (5%).
	//   Its list only holds cells of growing zones and of plant grower buildings, so a cell with neither gets
	//   the "not here" answer at once. Only for work givers that use WorkGiver_Grower's own list, and not while
	//   another mod patches that list method in a way that could change it. A void prefix, postfix or finalizer
	//   that takes nothing but __state / __originalMethod / __instance cannot (WOWGAG's Performance Patch times
	//   the call this way, which kept this answer switched off in the first build).
	// Measured 2026-12-09 on that cell, same trace method: 1.7 s -> 84 ms per click without the grower answer,
	// 68 ms with it ("398 grow zone walks not needed" per 200 menus). The menu itself is unchanged (18 options).
	static class RightClickMenuScans
	{
		static readonly Dictionary<(WorkGiver_Scanner, Pawn), HashSet<Thing>> listed = new();
		static readonly HashSet<Thing> nothingListed = new();
		static readonly Dictionary<Type, bool> growerOwnList = new();
		static Dictionary<string, Dictionary<Pawn, FloatMenuOption>> rcActions;
		static int rcFrame;
		static Vector2 rcMouse;
		static MethodInfo growerCells;
		static bool? growerCellsPatched;
		static bool inMenu;   // sets are only kept while one GetOptions call runs: a caller outside it gets the game's own walk
		static int menus, lists, listAnswers, rcReused, hdAnswers, growerAnswers;

		internal static void Init(Harmony harmony)
		{
			var me = typeof(RightClickMenuScans);
			var options = Harmony3StrictCompatMod.Target("RimWorld.FloatMenuMakerMap:GetOptions");
			var skip = Harmony3StrictCompatMod.Target("RimWorld.FloatMenuOptionProvider_WorkGivers:ScannerShouldSkip");
			var option = Harmony3StrictCompatMod.Target("RimWorld.FloatMenuOptionProvider_WorkGivers:GetWorkGiverOption");
			if (options != null && skip != null)
			{
				harmony.Patch(options, prefix: new HarmonyMethod(me, nameof(NewMenu)), finalizer: new HarmonyMethod(me, nameof(MenuDone)));
				harmony.Patch(skip, prefix: new HarmonyMethod(me, nameof(NotInList)) { priority = Priority.Last });
			}
			growerCells = AccessTools.DeclaredMethod(typeof(WorkGiver_Grower), nameof(WorkGiver_Grower.PotentialWorkCellsGlobal));
			if (option != null && growerCells != null
				&& Harmony3StrictCompatMod.Target("RimWorld.WorkGiver_Grower+<PotentialWorkCellsGlobal>d__4:MoveNext") != null)
				harmony.Patch(option, prefix: new HarmonyMethod(me, nameof(NoGrowSpotHere)));
			if (Harmony3StrictCompatMod.Target("ReverseCommands.Tools:GetPawnActions") is { } actions
				&& Harmony3StrictCompatMod.Target("ReverseCommands.Selector_HandleMapClicks_Patch:Prefix") != null
				&& Harmony3StrictCompatMod.Target("ReverseCommands.MainTabsRoot_HandleLowPriorityShortcuts_Patch:Prefix") != null)
				harmony.Patch(actions, prefix: new HarmonyMethod(me, nameof(RcSameClick)), postfix: new HarmonyMethod(me, nameof(RcKeep)));
			if (Harmony3StrictCompatMod.Target("HaulersDream.Patch_SuppressVanillaLoadFloatMenu:Prefix") is { } hdPrefix)
				harmony.Patch(hdPrefix, prefix: new HarmonyMethod(me, nameof(HdLoadGiversOnly)));
		}

		static void NewMenu()
		{
			listed.Clear();
			inMenu = true;
			if (++menus == 200)
				Log.Message($"[Harmony3StrictCompat] Right-click menu: 200 menus built; {lists} work giver lists walked for {listAnswers} \"is it listed\" questions, "
					+ $"Reverse Commands reused its menu {rcReused} times, {hdAnswers} Hauler's Dream hauling checks and {growerAnswers} grow zone walks not needed");
		}

		static void MenuDone()
		{
			inMenu = false;
			listed.Clear();
		}

		static bool NotInList(Pawn pawn, WorkGiver_Scanner scanner, Thing t, ref bool __result)
		{
			if (!inMenu || scanner.PotentialWorkThingRequest.Accepts(t)) return true;
			if (!listed.TryGetValue((scanner, pawn), out var things))
			{
				var list = scanner.PotentialWorkThingsGlobal(pawn);
				listed[(scanner, pawn)] = things = list == null ? nothingListed : new HashSet<Thing>(list);
				lists++;
			}
			listAnswers++;
			if (things.Contains(t)) return true;
			__result = true;
			return false;
		}

		static bool NoGrowSpotHere(Pawn pawn, WorkGiverDef workGiver, LocalTargetInfo target, ref FloatMenuOption __result)
		{
			if (target.HasThing || workGiver.Worker is not WorkGiver_Grower grower) return true;
			var type = grower.GetType();
			if (!growerOwnList.TryGetValue(type, out bool own))
				// DeclaringType, not ==: a MethodInfo reached through a subclass never equals the base class's own
				growerOwnList[type] = own = AccessTools.Method(type, nameof(WorkGiver_Grower.PotentialWorkCellsGlobal))?.DeclaringType == typeof(WorkGiver_Grower);
			if (!own) return true;
			if (growerCellsPatched == null)
			{
				var changer = Harmony.GetPatchInfo(growerCells) is not { } info ? null
					: info.Transpilers.Concat(info.Prefixes).Concat(info.Postfixes).Concat(info.Finalizers).FirstOrDefault(p =>
						info.Transpilers.Contains(p) || p.PatchMethod.ReturnType != typeof(void)
						|| p.PatchMethod.GetParameters().Any(a => a.Name != "__state" && a.Name != "__originalMethod" && a.Name != "__instance"));
				growerCellsPatched = changer != null;
				if (changer != null)
					Log.Message($"[Harmony3StrictCompat] Right-click menu: grow zone walk stays, {changer.owner} patches WorkGiver_Grower.PotentialWorkCellsGlobal with {changer.PatchMethod.DeclaringType?.Name}.{changer.PatchMethod.Name}");
			}
			if (growerCellsPatched.Value) return true;
			var map = pawn.Map;
			var cell = target.Cell;
			if (map.zoneManager.ZoneAt(cell) is Zone_Growing) return true;
			var here = cell.GetThingList(map);
			for (int i = 0; i < here.Count; i++)
				if (here[i] is Building_PlantGrower) return true;
			JobFailReason.Clear();   // as the game does before it finds the cell missing from the list
			growerAnswers++;
			__result = null;
			return false;
		}

		static bool RcSameClick(ref Dictionary<string, Dictionary<Pawn, FloatMenuOption>> __result)
		{
			var kept = rcActions;
			rcActions = null;
			if (kept == null || rcFrame != Time.frameCount || Event.current == null || Event.current.mousePosition != rcMouse) return true;
			rcReused++;
			__result = kept;
			return false;
		}

		static void RcKeep(Dictionary<string, Dictionary<Pawn, FloatMenuOption>> __result, bool __runOriginal)
		{
			if (!__runOriginal || Event.current == null) return;
			rcActions = __result;
			rcFrame = Time.frameCount;
			rcMouse = Event.current.mousePosition;
		}

		// Prefix on Hauler's Dream's own prefix; __result here is that prefix's "run the original" answer.
		static bool HdLoadGiversOnly(WorkGiverDef workGiver, ref bool __result)
		{
			var giver = workGiver?.giverClass;
			if (giver == typeof(WorkGiver_LoadTransporters) || giver == typeof(WorkGiver_HaulToPortal)) return true;
			hdAnswers++;
			__result = true;
			return false;
		}
	}

	// ---- TD Enhancement Pack: urgent refill scan asks its cheap questions first ------------------------------
	// WorkGiver_HaulUrgentlyRefill.PotentialWorkThingsGlobal lists every haulable thing on the map and runs
	// StoreUtility.IsInValidBestStorage (a full better-storage search) on each BEFORE it looks at whether any
	// storage marked "urgent refill" has a cell to refill and accepts the thing: about 5% of the tick with nothing
	// marked (tick trace + sampling profile, 30 colonists, 2026-11-20) and still 3.6% with one display table
	// marked (sampling profile 2026-11-30). The prefix builds the same list in the same order with the tests
	// reordered: nothing marked gives an empty list, the map-wide walk only runs while a marked storage has a
	// cell to refill, and the storage search only runs for things such a storage accepts.
	[StaticConstructorOnStartup]
	static class TdUrgentRefillIdle
	{
		static readonly Type compType = AccessTools.TypeByName("TD_Enhancement_Pack.RefillZoneComp");
		static readonly FieldInfo buildings = compType == null ? null : AccessTools.Field(compType, "markedForRefillBuilding");
		static readonly FieldInfo stockpiles = compType == null ? null : AccessTools.Field(compType, "markedForRefillStockpile");

		static Func<IntVec3, Map, bool> needsRefill;
		static int scans, walks;

		static TdUrgentRefillIdle()
		{
			var scan = Harmony3StrictCompatMod.Target("TD_Enhancement_Pack.WorkGiver_HaulUrgentlyRefill:PotentialWorkThingsGlobal");
			var cell = Harmony3StrictCompatMod.Target("TD_Enhancement_Pack.WorkGiver_HaulUrgentlyRefill:NeedsRefill");
			if (scan == null || cell == null || buildings == null || stockpiles == null) return;
			needsRefill = (Func<IntVec3, Map, bool>)cell.CreateDelegate(typeof(Func<IntVec3, Map, bool>));
			new Harmony("sammael.harmony3strictcompat").Patch(scan, prefix: new HarmonyMethod(typeof(TdUrgentRefillIdle), nameof(CheapTestsFirst)));
		}

		static bool CheapTestsFirst(Pawn pawn, ref IEnumerable<Thing> __result)
		{
			var map = pawn.Map;
			var comp = map?.GetComponent(compType);
			if (comp == null || buildings.GetValue(comp) is not HashSet<Building_Storage> marked
				|| stockpiles.GetValue(comp) is not HashSet<Zone_Stockpile> zones) return true;
			__result = Enumerable.Empty<Thing>();
			if (marked.Count == 0 && zones.Count == 0) return false;
			// TD's RefillZoneExtensions.IsMarkedForRefill, answered from the two sets already in hand
			var groups = map.haulDestinationManager.AllGroupsListForReading.FindAll(g =>
				g.parent is Building_Storage b ? marked.Contains(b) : g.parent is Zone_Stockpile z && zones.Contains(z));
			var things = groups.SelectMany(g => g.HeldThings.Where(t => t.def.EverStorable(false) && !g.Settings.AllowedToAccept(t)));
			var need = groups.FindAll(g => g.CellsList.Any(c => needsRefill(c, map)));
			if (need.Count > 0)
				things = things.Concat(map.listerThings.ThingsInGroup(ThingRequestGroup.HaulableEver)
					.Where(t => need.Any(g => g.Settings.AllowedToAccept(t)) && !StoreUtility.IsInValidBestStorage(t)));
			__result = things.Where(t => HaulAIUtility.PawnCanAutomaticallyHaulFast(pawn, t, false));
			if (need.Count > 0) walks++;
			if (++scans == 300)
				Log.Message($"[Harmony3StrictCompat] Urgent refill scan: 300 work turns, {walks} with a marked storage that has a cell to refill (only those walk the map, and search storage only for things it accepts)");
			return false;
		}
	}

	// ---- Better Beggars: a beggar quest with nothing to ask for (seen 2026-11-23, colony split by a gravship) ----
	// Its "want thing" quests (items, drugs) choose the request on QuestGen_Get.GetMap(), which picks a random player
	// home map with a free colonist, and RunInt calls it again instead of reusing TestRunInt's map. With two such maps
	// (the old home and the gravship site) the can-fire test passed on the stocked home while RunInt landed on the
	// bare site: no item was found, RunInt went on anyway, the beggars arrived with an empty request ("ERR" in the
	// quest text), LordJob_BegForItems counted nothing asked as already given, and they left at once with the quest
	// marked a success. RunInt now first runs the node's own TestRunInt on each candidate map (random order) and is
	// built on the first one that passes; GetMap returns that map until RunInt ends. When no map passes, the test
	// already kept the quest from firing.
	// ponytail: the test uses 0.85 x points like Better Beggars' own TestRunInt; a request multiplier set above 0.85
	// can still find nothing in RunInt. Check the real value too if someone raises it.
	static class BbRequestOnStockedMap
	{
		static Map pinned;

		internal static void Init(Harmony harmony)
		{
			var getMap = Harmony3StrictCompatMod.Target("RimWorld.QuestGen.QuestGen_Get:GetMap");
			if (getMap == null) return;
			bool any = false;
			foreach (var node in new[] { "BetterBeggars.QuestNode_Root_Beggars_WantThing_Vanilla", "BetterBeggars.QuestNode_Root_Beggars_WantThing_Drugs" })
			{
				var run = Harmony3StrictCompatMod.Target(node + ":RunInt", optional: true);
				if (run == null || Harmony3StrictCompatMod.Target(node + ":TestRunInt", optional: true) == null) continue;
				harmony.Patch(run, prefix: new HarmonyMethod(typeof(BbRequestOnStockedMap), nameof(PinStockedMap)),
					finalizer: new HarmonyMethod(typeof(BbRequestOnStockedMap), nameof(Unpin)));
				any = true;
			}
			if (any) harmony.Patch(getMap, postfix: new HarmonyMethod(typeof(BbRequestOnStockedMap), nameof(PinnedMap)));
		}

		static void PinStockedMap(RimWorld.QuestGen.QuestNode __instance)
		{
			pinned = null;
			var test = AccessTools.Method(__instance.GetType(), "TestRunInt");
			var slate = RimWorld.QuestGen.QuestGen.slate;
			// Same candidates as vanilla GetMap(false, null, false): player homes off space layers with a free colonist.
			foreach (var map in Find.Maps.Where(m => m.IsPlayerHome && !m.Tile.LayerDef.isSpace && m.mapPawns.FreeColonists.Any()).InRandomOrder().ToList())
			{
				pinned = map;
				if (test != null && (bool)test.Invoke(__instance, [slate])) return;
			}
			pinned = null;
		}

		static Exception Unpin(Exception __exception, RimWorld.QuestGen.QuestNode __instance)
		{
			if (__exception != null)
			{
				try { LogRunIntFailure(__instance); }
				catch (Exception e) { Log.Warning("[Harmony3StrictCompat] Better Beggars diagnostic failed: " + e); }
			}
			pinned = null;
			return __exception;
		}

		// Diagnostic (2026-12-10): a drug quest threw a NullReferenceException in RunInt after it chose Yayo x360 and
		// before it made the beggar faction, leaving an empty "ERR" quest. Every value RunInt reads in that window is
		// logged here, so the next failure names the null one. Remove once found.
		static void LogRunIntFailure(RimWorld.QuestGen.QuestNode node)
		{
			var slate = RimWorld.QuestGen.QuestGen.slate;
			var sb = new System.Text.StringBuilder("[Harmony3StrictCompat] Better Beggars " + node.GetType().Name + " failed; values RunInt reads:");
			var thing = slate?.Get<ThingDef>("requestedThing");
			sb.Append("\n  requestedThing=" + thing.ToStringSafe());
			if (thing != null && node.GetType().Name.Contains("Drugs"))
			{
				var drug = thing.GetCompProperties<CompProperties_Drug>();
				sb.Append("\n  CompProperties_Drug=" + drug.ToStringSafe() + " chemical=" + drug?.chemical.ToStringSafe()
					+ " addictionHediff=" + drug?.chemical?.addictionHediff.ToStringSafe());
				sb.Append("\n  comps=" + string.Join(", ", thing.comps.Select(c => c == null ? "null" : c.GetType().Name)));
			}
			sb.Append("\n  pinned map=" + pinned.ToStringSafe() + " mapPawns=" + (pinned?.mapPawns == null ? "null" : "ok")
				+ " population in slate=" + (slate?.Exists("population") ?? false));
			sb.Append("\n  FactionDefOf.Beggars=" + FactionDefOf.Beggars.ToStringSafe() + " WorldGrid.Surface=" + Find.WorldGrid?.Surface.ToStringSafe());
			var factions = Find.FactionManager.AllFactionsListForReading;
			var bad = factions.Where(f => f == null || f.def == null).Select(f => f == null ? "null entry" : "loadID " + f.loadID + " '" + f.Name + "' def=null").ToList();
			sb.Append("\n  factions=" + factions.Count + (bad.Count == 0 ? ", all with a def" : ", BAD: " + string.Join("; ", bad)));
			Log.Warning(sb.ToString());
		}

		static void PinnedMap(ref Map __result)
		{
			if (pinned != null) __result = pinned;
		}
	}

	// ---- Vanilla (Odyssey): a stale "leave ship" / "board ship" job ends once no engine asks for it -----------
	// The gravship launch ritual puts visitors into Building_GravEngine.pawnsToLeave (colony animals and mechs into
	// pawnsToBoard), and JobGiver_BoardOrLeaveGravship (replaced by Gravship Fleet's prefix, same jobs) then gives
	// LeaveShip / GotoShip. Both run JobDriver_BoardOrLeaveGravship, a JobDriver_StandAndBeSociallyActive: walk to
	// the spot, then stand with no end. The ritual's Cleanup nulls both lists and ends only the current job, so a
	// copy still in the job queue starts afterwards and the pawn stands until it collapses (seen 2026-11-23: a
	// Hospitality guest stood 1.5 days without food or sleep, 72 pemmican in her pack; her lost group then cost
	// -10 goodwill). The job now ends as soon as no grav engine on the pawn's map lists it. Engines are found per
	// def whose class is Building_GravEngine (vanilla plus Vanilla Gravship Expanded's), every one of them, as
	// Gravship Fleet does. The condition runs on the pawn's tick only while it has this job. Pawns in a ritual lord
	// are left alone: the launch ritual sends its own participants with GotoShip (JobGiver_GoToValidSubstructure)
	// without listing them, and the first build (bb89b53) ended those jobs at once, so colonists looped 10 jobs a
	// tick and could not board (2026-11-23 18:1x).
	static class GravshipStaleBoardOrLeave
	{
		static List<ThingDef> engineDefs;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("RimWorld.JobDriver_BoardOrLeaveGravship:GetGotoToil") is { } gotoToil)
				harmony.Patch(gotoToil, postfix: new HarmonyMethod(typeof(GravshipStaleBoardOrLeave), nameof(AddEndCondition)));
		}

		// GetGotoToil is called once per job while the driver builds its toils.
		static void AddEndCondition(JobDriver __instance)
		{
			var driver = __instance;
			driver.AddEndCondition(() => StillListed(driver) ? JobCondition.Ongoing : Ended(driver));
		}

		static bool StillListed(JobDriver driver)
		{
			var map = driver.pawn.MapHeld;
			if (map == null || driver.job == null) return true;
			// The launch ritual's own participants get GotoShip from JobGiver_GoToValidSubstructure (their ritual
			// duty), not from an engine list; the ritual ends those jobs itself. Only jobs outside a ritual are checked.
			if (driver.pawn.GetLord()?.LordJob is LordJob_Ritual) return true;
			engineDefs ??= DefDatabase<ThingDef>.AllDefsListForReading
				.Where(d => d.thingClass != null && typeof(Building_GravEngine).IsAssignableFrom(d.thingClass)).ToList();
			bool boarding = driver.job.def.boardingGravship;
			foreach (var def in engineDefs)
				foreach (var thing in map.listerThings.ThingsOfDef(def))
					if (thing is Building_GravEngine engine && (boarding ? engine.pawnsToBoard : engine.pawnsToLeave) is { } listed
						&& listed.Contains(driver.pawn))
						return true;
			return false;
		}

		static JobCondition Ended(JobDriver driver)
		{
			Log.Message($"[Harmony3StrictCompat] Gravship: {driver.pawn.LabelShort} stopped a stale {driver.job.def.defName} job; no grav engine on its map lists it any more");
			return JobCondition.Incompletable;
		}
	}

	// ---- Vanilla (Odyssey): gravcore subquest check on every tick (personal tweak) ----------------------------
	// QuestPart_SubquestGenerator_Gravcores.QuestPartTick asks CanGenerateSubquest every tick, and that getter first
	// counts the quest's pending and successful subquests by walking every quest in the game (LINQ, twice) before
	// the cheap tests: minimum time since the last subquest, then the random roll with a mean of 120,000 or
	// 300,000 ticks. Sampling profile: about 2.4% of main-thread time (2026-11-20). Same tests, cheap ones first:
	// the quest walk now runs only on a tick where the roll (or the maximum wait) says a subquest is due. The
	// roll is independent of the other tests, so the chance of a subquest on any tick is unchanged. One real
	// change: once the maximum wait has passed, the walk is retried every 250 ticks, not every tick.
	static class GravcoreSubquestTick
	{
		static AccessTools.FieldRef<QuestPart_SubquestGenerator_Gravcores, float> lastTick;
		static Func<QuestPart_SubquestGenerator_Gravcores, int> mtb, minTime, maxTime;
		static Func<QuestPart_SubquestGenerator_Gravcores, bool> canGenerate, tryGenerate;

		internal static void Init(Harmony harmony)
		{
			var tick = Harmony3StrictCompatMod.Target("RimWorld.QuestPart_SubquestGenerator_Gravcores:QuestPartTick");
			var can = Harmony3StrictCompatMod.Target("RimWorld.QuestPart_SubquestGenerator_Gravcores:get_CanGenerateSubquest");
			if (tick == null || can == null) return;
			var type = typeof(QuestPart_SubquestGenerator_Gravcores);
			lastTick = AccessTools.FieldRefAccess<QuestPart_SubquestGenerator_Gravcores, float>("lastSubquestTick");
			mtb = AccessTools.MethodDelegate<Func<QuestPart_SubquestGenerator_Gravcores, int>>(AccessTools.PropertyGetter(type, "MTB"));
			minTime = AccessTools.MethodDelegate<Func<QuestPart_SubquestGenerator_Gravcores, int>>(AccessTools.PropertyGetter(type, "MinTime"));
			maxTime = AccessTools.MethodDelegate<Func<QuestPart_SubquestGenerator_Gravcores, int>>(AccessTools.PropertyGetter(type, "MaxTime"));
			canGenerate = AccessTools.MethodDelegate<Func<QuestPart_SubquestGenerator_Gravcores, bool>>((MethodInfo)can);
			tryGenerate = AccessTools.MethodDelegate<Func<QuestPart_SubquestGenerator_Gravcores, bool>>(AccessTools.Method(type, "TryGenerateSubquest"));
			harmony.Patch(tick, prefix: new HarmonyMethod(typeof(GravcoreSubquestTick), nameof(Tick)));
		}

		static bool Tick(QuestPart_SubquestGenerator_Gravcores __instance)
		{
			float now = Find.TickManager.TicksGame, last = lastTick(__instance);
			if (__instance.subquestDefs.Count == 0 || Find.AnyPlayerHomeMap == null || now - last < minTime(__instance)) return false;
			// Past the maximum wait the original asks on every tick until a subquest can start (in the 30-colonist
			// save it had been asking for 16 million ticks: three subquests pending). Ask every 250 ticks instead.
			if (!Rand.MTBEventOccurs(mtb(__instance), 1f, 1f) && (now <= last + maxTime(__instance) || Find.TickManager.TicksGame % 250 != 0)) return false;
			if (canGenerate(__instance)) tryGenerate(__instance);
			return false;
		}
	}

	// ---- TD Enhancement Pack: "Empty Workbench" alert on benches that cannot have bills ----------------------
	// Alert_NoBill lists every work table that shows a Bills tab and has an empty bill stack. Altered Carbon's
	// neural editor (and its compact Gravship variant) is such a table, but no recipe names it: its bills are
	// created by its gizmos and are gone again when done, so the alert pointed at it permanently. Drop culprits
	// whose def has no recipes at all; nobody can add a bill to those by hand.
	// It also takes every map and ignores the owner, so campfires and benches in quest sites and settlements (under
	// fog too) were listed (2026-12-02). Drop culprits the player does not own as well.
	// Personal tweak: the gestalt engine (Reinforced Mechanoid 2) is never listed. It is a work table only for one rare
	// recipe, which needs engine level 1, and runs without bills.
	[StaticConstructorOnStartup]
	static class TdEmptyWorkbenchNoRecipes
	{
		static TdEmptyWorkbenchNoRecipes()
		{
			var report = Harmony3StrictCompatMod.Target("TD_Enhancement_Pack.Alert_NoBill:GetReport");
			if (report == null) return;
			new Harmony("sammael.harmony3strictcompat").Patch(report, postfix: new HarmonyMethod(typeof(TdEmptyWorkbenchNoRecipes), nameof(DropBenchesWithoutRecipes)));
		}

		static void DropBenchesWithoutRecipes(ref AlertReport __result)
		{
			if (__result.culpritsThings is not { Count: > 0 } benches) return;
			benches.RemoveAll(bench => bench.Faction != Faction.OfPlayer || bench.def.defName == "RM_GestaltEngine" || bench.def.AllRecipes.NullOrEmpty());
			if (benches.Count == 0) __result = AlertReport.Inactive;
		}
	}

	// ---- UI Rethemed - Architect: names on two lines (personal tweak) -----------------------------------------
	// Long names were cut to one line with "..." in two places:
	// 1. The cards of the designator grid. Since the DLL of 2026-12-02 UIR gives the label two lines itself
	//    (DesignatorGrid.LabelArea, unless its "compact labels" setting is on), so only point 3 is left there.
	// 2. The name in the Details panel header (DetailsPanel.Header), a 24 px single line beside the info and
	//    favourite buttons. When the name does not fit, the header (78 px in the column layout) grows by one line,
	//    the category row and the chips under it move down by the same amount, and the name is drawn wrapped.
	//    Whether it fits is measured where the name is drawn and applied from the next frame on. The strip
	//    layout (details across the bottom), whose header height is not its own, keeps the single line.
	// 3. With two lines available, a single word wider than the card ("Matterweaver") wrapped in the middle of
	//    the word ("Matterweave" / "r"). Since the DLL of 2026-12-06 every grid name (below the icon and over it,
	//    "names over icon") is cut in DesignatorGrid.FitName, which now gets its label from CardLabel: a word that
	//    does not fit the card's width is cut with "..." on its own, then the whole label is cut to the two lines.
	static class UirArchitectTwoLineNames
	{
		static Action<Rect, string, Color, GameFont, TextAnchor> oneLine;                 // CoreWidgets.Line
		static Action<Rect, string, TextAnchor, Color, GameFont> themeLabel;              // Theme.Label
		static float titleExtra, titlePending;
		static bool titleInColumn;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("UIRethemed.Architect.DesignatorGrid:FitName") is { } fitName)
				harmony.Patch(fitName, transpiler: new HarmonyMethod(typeof(UirArchitectTwoLineNames), nameof(CardLabelWholeWords)));
			var header = Harmony3StrictCompatMod.Target("UIRethemed.Architect.DetailsPanel:Header");
			var line = AccessTools.Method("UIRethemed.Core.CoreWidgets:Line", [typeof(Rect), typeof(string), typeof(Color), typeof(GameFont), typeof(TextAnchor)]);
			var label = AccessTools.Method("UIRethemed.Core.Theme:Label", [typeof(Rect), typeof(string), typeof(TextAnchor), typeof(Color), typeof(GameFont)]);
			if (header == null || line == null || label == null) return;
			oneLine = (Action<Rect, string, Color, GameFont, TextAnchor>)line.CreateDelegate(typeof(Action<Rect, string, Color, GameFont, TextAnchor>));
			themeLabel = (Action<Rect, string, TextAnchor, Color, GameFont>)label.CreateDelegate(typeof(Action<Rect, string, TextAnchor, Color, GameFont>));
			harmony.Patch(header, transpiler: new HarmonyMethod(typeof(UirArchitectTwoLineNames), nameof(HeaderTitleRoom)));
		}

		static IEnumerable<CodeInstruction> CardLabelWholeWords(IEnumerable<CodeInstruction> instructions)
		{
			var codes = instructions.ToList();
			var truncate = AccessTools.Method(typeof(GenText), nameof(GenText.TruncateHeight), [typeof(string), typeof(float), typeof(float), typeof(Dictionary<string, string>)]);
			var calls = codes.Where(c => c.Calls(truncate)).ToList();
			if (calls.Count != 1)
			{
				Log.Error($"[Harmony3StrictCompat] UIR Architect DesignatorGrid.FitName cuts {calls.Count} labels instead of one, long words may still split");
				return codes;
			}
			calls[0].operand = AccessTools.Method(typeof(UirArchitectTwoLineNames), nameof(CardLabel));
			return codes;
		}

		// Same arguments and cache use as GenText.TruncateHeight; the caller has set the tiny font.
		static string CardLabel(string label, float width, float height, Dictionary<string, string> cache)
		{
			if (cache != null && cache.TryGetValue(label, out string cut)) return cut;
			string whole = label;
			if (Text.CalcSize(label).x > width)
			{
				var words = label.Split(' ');
				for (int i = 0; i < words.Length; i++)
					if (Text.CalcSize(words[i]).x > width) words[i] = words[i].Truncate(width);
				whole = string.Join(" ", words);
			}
			cut = whole.TruncateHeight(width, height);
			if (cache != null) cache[label] = cut;
			return cut;
		}

		static IEnumerable<CodeInstruction> HeaderTitleRoom(IEnumerable<CodeInstruction> instructions)
		{
			var codes = instructions.ToList();
			var line = AccessTools.Method("UIRethemed.Core.CoreWidgets:Line", [typeof(Rect), typeof(string), typeof(Color), typeof(GameFont), typeof(TextAnchor)]);
			var height = codes.Where(c => c.opcode == OpCodes.Ldc_R4 && c.operand is float f && f == 78f).ToList();
			var below = codes.Where(c => c.opcode == OpCodes.Ldc_R4 && c.operand is float f && f == 26f).ToList();
			var lines = codes.Where(c => c.Calls(line)).ToList();
			if (height.Count != 1 || below.Count != 1 || lines.Count != 2)
			{
				Log.Error($"[Harmony3StrictCompat] UIR Architect DetailsPanel.Header: expected one 78, one 26 and two Line calls, found {height.Count}, {below.Count}, {lines.Count}; the name stays on one line");
				return codes;
			}
			lines[0].operand = AccessTools.Method(typeof(UirArchitectTwoLineNames), nameof(Title));
			var result = new List<CodeInstruction>(codes.Count + 2);
			foreach (var c in codes)
			{
				result.Add(c);
				if (c == height[0]) result.Add(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(UirArchitectTwoLineNames), nameof(ColumnHeaderHeight))));
				if (c == below[0]) result.Add(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(UirArchitectTwoLineNames), nameof(BelowTitle))));
			}
			return result;
		}

		// Runs only in the column layout (the strip layout takes its height from the strip), before the name is drawn.
		static float ColumnHeaderHeight(float height)
		{
			titleExtra = titlePending;
			titleInColumn = true;
			return height + titleExtra;
		}

		static float BelowTitle(float y) => y + titleExtra;

		// Same arguments as CoreWidgets.Line, which it replaces for the name only.
		static void Title(Rect rect, string text, Color color, GameFont font, TextAnchor anchor)
		{
			bool column = titleInColumn;
			titleInColumn = false;
			if (!column)
			{
				titleExtra = titlePending = 0f;
				oneLine(rect, text, color, font, anchor);
				return;
			}
			Text.Font = font;
			bool wraps = Text.CalcSize(text).x > rect.width;
			titlePending = wraps ? Text.LineHeightOf(font) : 0f;
			if (!wraps || titleExtra <= 0f)
			{
				Text.Font = GameFont.Small;
				oneLine(rect, text, color, font, anchor);
				return;
			}
			var area = new Rect(rect.x, rect.y, rect.width, rect.height + titleExtra);
			string cut = text.TruncateHeight(area.width, area.height);
			Text.Font = GameFont.Small;
			themeLabel(area, cut, TextAnchor.UpperLeft, color, font);
		}
	}

	// ---- UI Rethemed - Architect: groups start folded on the first open after launch --------------------------
	// The category list saves which groups are unfolded (MenuNode.collapsed, written to the mod's settings on
	// every fold) but not which category is selected (ArchitectFilter.view is a static, null after launch). On
	// the first open ArchitectTab.Opened falls back to the first row, and nothing folds groups on open, so the
	// group left unfolded in the last session shows open under a selection that is somewhere else. All groups
	// now fold once, before that first open. Nothing is written to the settings here: the next fold by hand
	// writes them as before.
	static class UirArchitectFoldedOnFirstOpen
	{
		static MethodInfo groups;      // MenuTree.Groups
		static FieldInfo collapsed;    // MenuNode.collapsed
		static bool done;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("UIRethemed.Architect.ArchitectTab:Opened") is not { } opened) return;
			groups = Harmony3StrictCompatMod.GetterByName("UIRethemed.Architect.MenuTree:Groups");
			collapsed = Harmony3StrictCompatMod.FieldByName("UIRethemed.Architect.MenuNode:collapsed");
			if (groups == null || collapsed == null)
			{
				Log.Error("[Harmony3StrictCompat] UIR Architect MenuTree.Groups or MenuNode.collapsed not found, groups keep the last session's fold state on the first open");
				return;
			}
			harmony.Patch(opened, prefix: new HarmonyMethod(typeof(UirArchitectFoldedOnFirstOpen), nameof(FoldOnce)));
		}

		static void FoldOnce()
		{
			if (done) return;
			done = true;
			foreach (object group in (System.Collections.IEnumerable)groups.Invoke(null, null))
				collapsed.SetValue(group, true);
		}
	}

	// ---- Vanilla + Loading Progress: no sound sample on a sustainer that already ended --------------------------
	// A SubSustainer starts its first sample from a LongEventHandler.ExecuteWhenFinished action. Loading Progress
	// (InGameDeferredActionReplacement) runs that queue over several frames, so a sustainer created during a load
	// can end first: Sustainer.Cleanup has already destroyed its worldRootObject, and the queued StartSample then
	// asks the destroyed object for its transform. Waylith throws "Object is not tracked by the Unity world"
	// (3-4 errors on every load) and the sample GameObject made just before is left behind. Vanilla runs the queue
	// in one frame, where the destroy is still pending. An ended sustainer never plays again (SustainerUpdate is
	// skipped once Ended and its samples were already cleaned up), so starting no sample loses no sound.
	static class NoSampleOnEndedSustainer
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("Verse.Sound.SubSustainer:StartSample") is { } start)
				harmony.Patch(start, prefix: new HarmonyMethod(typeof(NoSampleOnEndedSustainer), nameof(NotEnded)));
		}

		static bool NotEnded(Verse.Sound.SubSustainer __instance) => __instance.parent is not { Ended: true };
	}

	// ---- Vanilla: one "Adapted" text per pawn per second (seen with Alpha Armoury's tesla coil trait) ----------
	// StunHandler.Notify_DamageApplied throws the floating "Adapted" text for every stun damage instance that
	// lands on a pawn that has adapted, with no limit. An EMP grenade is one instance. A tesla coil bolt is an EMP
	// bullet plus an EMP explosion of radius 1.9 at each of up to four impacts (three chain bounces), from a
	// burst weapon: a group of adapted mechanoids gets dozens of instances per burst, and the texts pile up into
	// a white blob on each of them. The damage is unchanged; the text shows at most once per second per cell.
	static class AdaptedTextOncePerSecond
	{
		const int Interval = 60;
		static readonly Dictionary<IntVec3, int> lastShown = new();

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("RimWorld.StunHandler:Notify_DamageApplied") is { } applied)
				harmony.Patch(applied, transpiler: new HarmonyMethod(typeof(AdaptedTextOncePerSecond), nameof(Throttle)));
		}

		static IEnumerable<CodeInstruction> Throttle(IEnumerable<CodeInstruction> instructions)
		{
			var codes = instructions.ToList();
			var throwText = AccessTools.Method(typeof(MoteMaker), nameof(MoteMaker.ThrowText), [typeof(Vector3), typeof(Map), typeof(string), typeof(Color), typeof(float)]);
			var calls = codes.Where(c => c.Calls(throwText)).ToList();
			if (calls.Count != 1)
			{
				Log.Error($"[Harmony3StrictCompat] StunHandler.Notify_DamageApplied throws {calls.Count} texts instead of one, \"Adapted\" text not limited");
				return codes;
			}
			calls[0].operand = AccessTools.Method(typeof(AdaptedTextOncePerSecond), nameof(ThrowTextOncePerSecond));
			return codes;
		}

		// Same arguments as MoteMaker.ThrowText. The text is thrown one cell up and right of the pawn, so the cell
		// stands in for the pawn; a pawn that moved on gets its text again, which is rare enough.
		static void ThrowTextOncePerSecond(Vector3 loc, Map map, string text, Color color, float timeBeforeStartFadeout)
		{
			int now = Find.TickManager.TicksGame;
			var cell = new IntVec3((int)loc.x, map?.Index ?? 0, (int)loc.z);
			if (lastShown.TryGetValue(cell, out int shown) && (uint)(now - shown) < Interval) return;
			if (lastShown.Count > 512) lastShown.Clear();
			lastShown[cell] = now;
			MoteMaker.ThrowText(loc, map, text, color, timeBeforeStartFadeout);
		}
	}

	// ---- Vanilla: a blocked hit adds no disease (seen with Alpha Genes' plagued shamblers) -------------------
	// Pawn_HealthTracker.PostApplyDamage adds a damage def's additionalHediffs with severity damage dealt x
	// severityPerDamageDealt, scaled by the victim stat, and adds it when that is >= 0. PostApplyDamage runs for
	// every hit, also one the armor fully blocked (0 damage dealt) or one on a pawn with 100% of the scaling stat,
	// so the hediff is added at severity 0. Alpha Genes' "shambler plague" is discoverable: the add sends its
	// "Disease: Shambler plague" letter, and the next health tick removes the hediff (Severity <= 0), so the
	// pawn's health tab never shows it (seen 2026-11-21, two letters for an armored pawn). Only > 0 is added now.
	static class NoZeroSeverityDamageHediffs
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("Verse.Pawn_HealthTracker:PostApplyDamage") is { } post)
				harmony.Patch(post, transpiler: new HarmonyMethod(typeof(NoZeroSeverityDamageHediffs), nameof(OnlyPositive)));
		}

		// The test is "ldloc num; ldc.r4 0; blt.un skip", right before ldloc entry; ldfld entry.hediff.
		static IEnumerable<CodeInstruction> OnlyPositive(IEnumerable<CodeInstruction> instructions)
		{
			var codes = instructions.ToList();
			var hediffField = AccessTools.Field(typeof(DamageDefAdditionalHediff), nameof(DamageDefAdditionalHediff.hediff));
			var tests = Enumerable.Range(2, Math.Max(0, codes.Count - 2))
				.Where(i => codes[i].LoadsField(hediffField) && (codes[i - 2].opcode == OpCodes.Blt_Un_S || codes[i - 2].opcode == OpCodes.Blt_Un)
					&& codes[i - 3].opcode == OpCodes.Ldc_R4 && (float)codes[i - 3].operand == 0f)
				.ToList();
			if (tests.Count != 1)
			{
				Log.Error($"[Harmony3StrictCompat] Pawn_HealthTracker.PostApplyDamage has {tests.Count} severity tests instead of one, zero-severity damage hediffs not skipped");
				return codes;
			}
			codes[tests[0] - 2].opcode = OpCodes.Ble_Un;
			return codes;
		}
	}

	// ---- Altered Carbon 2: childbirth is not held in a sleeve casket --------------------------------------------
	// The sleeve casket is a Building_Bed (a medical one, with the best tend bonus). Altered Carbon keeps it out of
	// ordinary bed searches by taking its def off RestUtility's sorted bed lists, but the childbirth ritual does
	// not use those lists: its targets, its "target still allowed" check and the mother role all ask
	// PregnancyUtility.IsUsableBedFor, which only runs RestUtility.IsValidBedFor, and that accepts the casket.
	// Started from the mother's own gizmo the ritual therefore picked a casket, and the attendant carried her
	// there (seen 2026-11-20, with "Could not reserve ... for job DeliverToBed ... AC_SleeveCasket" when a
	// doctor was rescuing her to a hospital bed at the same time). A sleeve casket is no bed for a birth.
	static class AcNoBirthInSleeveCasket
	{
		static Type casket;

		internal static void Init(Harmony harmony)
		{
			casket = AccessTools.TypeByName("AlteredCarbon.Building_SleeveCasket");
			if (casket != null && Harmony3StrictCompatMod.Target("RimWorld.PregnancyUtility:IsUsableBedFor") is { } usable)
				harmony.Patch(usable, postfix: new HarmonyMethod(typeof(AcNoBirthInSleeveCasket), nameof(NotACasket)));
		}

		static void NotACasket(Building_Bed bed, ref bool __result)
		{
			if (__result && casket.IsInstanceOfType(bed)) __result = false;
		}
	}

	// ---- Altered Carbon 2: gene chemical dependency in sleeve caskets and repurposed corpses ---------------------
	// The sleeve casket is a spawned bed, not a vanilla cryptosleep container: its AC_CryptoStasis hediff pauses
	// needs, pregnancy, disease and bleeding, but HediffComp_SeverityPerDay keeps ticking, so a gene chemical
	// dependency (GeneticDrugNeed, +0.2/day, lethal at 12) kills a stored sleeve after ~60 days. Seen 2026-12-09:
	// an empty go-juice-dependent sleeve died in a powered casket with no other change to its health.
	// Repurposing that corpse then copies the dependency at 12. FinishGrowth removes injuries and missing parts but
	// not this (everCurableByItem false, so Notify_Resurrected keeps it too); after the resurrect ShouldBeDead() is
	// still true, and vanilla then removes every hediff without keepOnBodyPartRestoration: all bionics and implants.
	// Fix: dependency growth is 0 while in stasis, and the gestator resets the dependency before it resurrects.
	static class AcSleeveChemicalDependency
	{
		static HediffDef stasis;
		static Func<Building, Pawn> innerPawn;

		internal static void Init(Harmony harmony)
		{
			// Init runs in the mod constructor, before defs load: gate on AC's type, look the def up on first use.
			if (AccessTools.TypeByName("AlteredCarbon.Building_SleeveGestator") == null) return;
			if (Harmony3StrictCompatMod.Target("Verse.HediffComp_SeverityPerDay:SeverityChangePerDay") is { } perDay)
				harmony.Patch(perDay, postfix: new HarmonyMethod(typeof(AcSleeveChemicalDependency), nameof(PausedInStasis)));
			if (Harmony3StrictCompatMod.Target("AlteredCarbon.Building_SleeveGestator:FinishGrowth") is { } finish
				&& AccessTools.PropertyGetter(finish.DeclaringType, "InnerPawn") is { } getter)
			{
				innerPawn = b => (Pawn)getter.Invoke(b, null);
				harmony.Patch(finish, prefix: new HarmonyMethod(typeof(AcSleeveChemicalDependency), nameof(ResetBeforeResurrect)));
			}
		}

		static void PausedInStasis(HediffComp_SeverityPerDay __instance, ref float __result)
		{
			if (__result > 0f && __instance.parent is Hediff_ChemicalDependency
				&& (stasis ??= DefDatabase<HediffDef>.GetNamedSilentFail("AC_CryptoStasis")) != null
				&& __instance.Pawn.health.hediffSet.HasHediff(stasis))
				__result = 0f;
		}

		static void ResetBeforeResurrect(Building __instance)
		{
			if (innerPawn(__instance) is not { } pawn) return;
			foreach (var dependency in pawn.health.hediffSet.hediffs.OfType<Hediff_ChemicalDependency>().ToList())
				dependency.Severity = dependency.def.initialSeverity;
		}
	}

	// ---- 1trickPwnyta's Ideology Patch: pawn generation freeze from its "Look change desired" fix --------------
	// Its postfix on PawnStyleItemChooser.WantsToUseStyle asks LookChangeDesiredUtility.CanUseStyle, which (outside
	// the styling station) builds two lists over every hair, beard or tattoo def (genes allow it / the ideoligion
	// does not say Never) and intersects them, on every call. Vanilla RandomHairFor asks once per candidate hairstyle,
	// so each generated pawn costs (hair defs)^2 list work: a 207-shambler swarm froze the game 30 s, 27 s of it in
	// here (dotnet-trace, 2026-11-21). Same rule without lists: a style passes when the pawn's genes and ideoligion
	// both accept it; otherwise it passes only when no style of that kind satisfies both. The mod's styling-station
	// cache (one list shared by every pawn) is not kept; each answer is for the pawn asked.
	static class IpCanUseStyleNoLists
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("IdeologyPatch.LookChangeDesiredFix.LookChangeDesiredUtility:CanUseStyle") is { } canUse)
				harmony.Patch(canUse, prefix: new HarmonyMethod(typeof(IpCanUseStyleNoLists), nameof(CanUseStyle)));
		}

		static bool CanUseStyle(Pawn pawn, StyleItemDef style, TattooType? tattooType, ref bool __result)
		{
			__result = style switch
			{
				HairDef => Allowed(pawn, style, DefDatabase<HairDef>.AllDefsListForReading, null),
				BeardDef => Allowed(pawn, style, DefDatabase<BeardDef>.AllDefsListForReading, null),
				TattooDef when tattooType.HasValue => Allowed(pawn, style, DefDatabase<TattooDef>.AllDefsListForReading, tattooType),
				_ => true,
			};
			return false;
		}

		static bool Allowed(Pawn pawn, StyleItemDef style, IReadOnlyList<StyleItemDef> all, TattooType? type)
		{
			if (Fits(pawn, style, type)) return true;
			for (int i = 0; i < all.Count; i++)
				if (Fits(pawn, all[i], type)) return false;
			return true;
		}

		static bool Fits(Pawn pawn, StyleItemDef s, TattooType? type) =>
			(type == null || ((TattooDef)s).tattooType == type.Value)
			&& (pawn.genes == null || pawn.genes.StyleItemAllowed(s))
			&& pawn.Ideo != null && pawn.Ideo.style.GetFrequency(s) != StyleItemFrequency.Never;
	}

	// ---- Common Sense: "Getting random element from empty collection" on uncraftable food ---------------------
	// With "add meal ingredients" on, its ThingMaker.MakeThing postfix gives a food item with an empty ingredient
	// list the ingredients of a random recipe that makes it. For food no recipe makes, the pick is from an empty
	// list: a warning, and since the miss is never cached, a fresh scan of every recipe plus another warning each
	// time such a stack is split (hauling). Skip the postfix for defs no ingredient recipe produces, which is exactly
	// when it would find nothing. Patched once defs are final, so the product set includes generated recipes.
	[StaticConstructorOnStartup]
	static class CommonSenseUncraftableFood
	{
		static readonly HashSet<ThingDef> products = new();

		static CommonSenseUncraftableFood()
		{
			var postfix = Harmony3StrictCompatMod.Target("CommonSense.Patches.ThingMaker_MakeThing_CommonSensePatch:Postfix");
			if (postfix == null) return;
			foreach (var recipe in DefDatabase<RecipeDef>.AllDefsListForReading)
				if (!recipe.ingredients.NullOrEmpty() && recipe.products != null)
					foreach (var p in recipe.products)
						if (p?.thingDef != null) products.Add(p.thingDef);
			new Harmony("sammael.harmony3strictcompat").Patch(postfix,
				prefix: new HarmonyMethod(typeof(CommonSenseUncraftableFood), nameof(HasRecipe)));
		}

		static bool HasRecipe(ThingDef def) => def == null || products.Contains(def);
	}

	// ---- Surgery menu icons (personal tweak, not a fix) -------------------------------------------------------
	// The operations float menu (HealthCardUtility.GenerateSurgeryOption) shows recipe.UIIconThing for everything
	// except drugs and body part removal, and that is only set when the recipe declares uiIconThing or makes exactly
	// one product. Install and implant removal recipes almost never do, so they get vanilla's grey placeholder.
	// Fill the icon once at startup: the non-medicine fixed ingredient (the implant being installed), else the
	// item the removed/added hediff drops. Recipes that already have an icon are left alone.
	[StaticConstructorOnStartup]
	static class SurgeryIcons
	{
		static SurgeryIcons()
		{
			var iconThing = AccessTools.FieldRefAccess<RecipeDef, ThingDef>("uiIconThing");
			int filled = 0;
			foreach (var recipe in DefDatabase<RecipeDef>.AllDefsListForReading)
			{
				if (!recipe.IsSurgery || recipe.UIIconThing != null || recipe.UIIcon != null || recipe.workerClass == null) continue;
				if (typeof(Recipe_AdministerIngestible).IsAssignableFrom(recipe.workerClass)
					|| typeof(Recipe_RemoveBodyPart).IsAssignableFrom(recipe.workerClass)) continue;   // own icon source
				var icon = recipe.ingredients?.FirstOrDefault(i => i.IsFixedIngredient && !i.FixedIngredient.IsMedicine)?.FixedIngredient
					?? recipe.removesHediff?.spawnThingOnRemoved ?? recipe.addsHediff?.spawnThingOnRemoved;
				if (icon == null) continue;
				iconThing(recipe) = icon;
				filled++;
			}
			Log.Message($"[Harmony3StrictCompat] Surgery icons filled for {filled} recipes");
		}
	}

	// ---- Hospitality vending machine works as a fridge (personal tweak, not a fix) ---------------------------
	// 1.7/Patches/VendingMachine_Fridge.xml raises its draw to 100 W. While it has power, items stored in it read
	// the same temperature as in [sbz] Fridge's fridges (ambient - 100, floored at -10 C), so food freezes and stops
	// rotting. Done here instead of turning it into an Adaptive Storage thing because already-built machines keep
	// their saved class and would need rebuilding.
	[StaticConstructorOnStartup]
	static class VendingFridge
	{
		static readonly ThingDef machine = DefDatabase<ThingDef>.GetNamedSilentFail("VendingMachine");

		static VendingFridge()
		{
			if (machine == null) return;
			new Harmony("sammael.harmony3strictcompat").Patch(AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.AmbientTemperature)),
				postfix: new HarmonyMethod(typeof(VendingFridge), nameof(Chill)));
		}

		static void Chill(Thing __instance, ref float __result)
		{
			if (__result <= -10f || __instance.def.category != ThingCategory.Item || !__instance.Spawned) return;
			if (__instance.Map.edificeGrid[__instance.Position] is not Building b || b.def != machine) return;
			if (b.GetComp<CompPowerTrader>() is { PowerOn: false }) return;
			__result = Mathf.Max(__result - 100f, -10f);
		}
	}

	// ---- Hauler's Dream x Kanban Stockpile Continue: HD overfills Kanban's max stack size --------------------
	// Kanban caps a storage's stacks (max stack size) by clamping vanilla HaulToCellStorageJob / HaulToStorageJob and
	// by refusing to absorb into a stack already at the cap. HD plans its bulk pick-up from vanilla
	// GetItemStackSpaceLeftFor (a full stackLimit per slot) and its inventory unload drops the whole carried stack on
	// the cell it found, so vending machines capped at 25 held stacks of 248 and 48 insect cheese. Kanban's "remove
	// excess" then hauls the surplus out and HD hauls it back whenever there is room: churn, and HD's net-zero
	// warnings. While HD measures storage space, each slot of a capped storage counts at the cap. When HD unloads onto
	// a capped cell it drops only what that cell may still take; the rest stays in inventory and HD's unload loop
	// finds it the next cell. Storage without a Kanban max stack size is untouched.
	[StaticConstructorOnStartup]
	static class HdKanbanStackCap
	{
		internal delegate bool KanbanGet(IStoreSettingsParent owner, out int srt, out int ssl, out int mss);

		static readonly KanbanGet kanbanGet;
		static readonly Func<bool> hdInsideSpaceScan;
		static readonly FieldInfo countToDrop;

		static HdKanbanStackCap()
		{
			var get = Harmony3StrictCompatMod.Target("KanbanStockpileContinue.KanbanStockpileAPI:TryGetSettings");
			var scan = Harmony3StrictCompatMod.Target("HaulersDream.StorageCommitments:get_InsideSpaceScan");
			var find = Harmony3StrictCompatMod.Target("HaulersDream.JobDriver_UnloadHauledInventory:FindTargetOrDrop");
			Harmony3StrictCompatMod.Target("HaulersDream.JobDriver_UnloadHauledInventory+<>c__DisplayClass15_0:<FindTargetOrDrop>b__0"); // fingerprint only: the toil body wrapped below
			if (get == null || scan == null || find == null) return;
			countToDrop = AccessTools.Field(find.DeclaringType, "countToDrop");
			if (countToDrop == null)
			{
				Log.Error("[Harmony3StrictCompat] HaulersDream.JobDriver_UnloadHauledInventory.countToDrop no longer exists: its mod updated, remove or redo this fix");
				return;
			}
			kanbanGet = (KanbanGet)get.CreateDelegate(typeof(KanbanGet));
			hdInsideSpaceScan = (Func<bool>)scan.CreateDelegate(typeof(Func<bool>));
			var harmony = new Harmony("sammael.harmony3strictcompat");
			harmony.Patch(AccessTools.Method(typeof(GridsUtility), nameof(GridsUtility.GetItemStackSpaceLeftFor)),
				postfix: new HarmonyMethod(typeof(HdKanbanStackCap), nameof(CapSpace)));
			harmony.Patch(find, postfix: new HarmonyMethod(typeof(HdKanbanStackCap), nameof(WrapFindToil)));
		}

		// Same sum as vanilla (room in same-def stacks + free slots), counted the way Kanban's cell check
		// (NoStorageBlockersIn) decides: a stack takes more only below the refill threshold (count*100 <= size*srt),
		// and new stacks only while the storage's similar stacks (each ceil(count/mss), over the building's slot group)
		// stay under the similar stack limit. Counting the limit per cell made HD see room in two linked animal feeders
		// that already held their one hay stack each: it picked cellar hay up, Kanban refused every feeder cell, and the
		// hay went straight back (6x net-zero, HD backoff, "yielded no actual job").
		static void CapSpace(IntVec3 c, Map map, ThingDef itemDef, ref int __result)
		{
			if (__result <= 0 || !hdInsideSpaceScan() || map.haulDestinationManager.SlotGroupAt(c) is not { } group
				|| !kanbanGet(group.Settings.owner, out int srt, out int ssl, out int mss)
				|| (mss <= 0 || mss >= itemDef.stackLimit) && ssl <= 0 && srt >= 100) return;
			int size = mss > 0 ? Math.Min(mss, itemDef.stackLimit) : itemDef.stackLimit;
			int room = 0, items = 0;
			foreach (var t in map.thingGrid.ThingsListAt(c))
			{
				if (t.def.category == ThingCategory.Item) items++;
				if (t.def == itemDef && t.stackCount * 100L <= (long)size * srt) room += Math.Max(size - t.stackCount, 0);
			}
			int newStacks = Math.Max(c.GetMaxItemsAllowedInCell(map) - items, 0);
			if (ssl > 0 && newStacks > 0)
			{
				int similar = 0;
				foreach (var cell in group.CellsList)
					foreach (var t in map.thingGrid.ThingsListAt(cell))
						if (t.def == itemDef)
							similar += mss > 0 ? (t.stackCount + mss - 1) / mss : 1;
				newStacks = Math.Min(newStacks, Math.Max(ssl - similar, 0));
			}
			__result = Math.Min(__result, room + newStacks * size);
		}

		static void WrapFindToil(JobDriver __instance, Toil __result)
		{
			var find = __result.initAction;
			__result.initAction = () =>
			{
				find();
				CapDrop(__instance);
			};
		}

		// The drop lands in the first stack below the cap (Kanban refuses to absorb into one at the cap), else as a
		// new stack.
		static void CapDrop(JobDriver driver)
		{
			var job = driver.job;
			if (driver.ended || job.targetB.HasThing || !job.targetB.Cell.IsValid || job.targetA.Thing is not { } thing) return;
			var map = driver.pawn.Map;
			int count = (int)countToDrop.GetValue(driver);
			if (count <= 0 || map?.haulDestinationManager.SlotGroupAt(job.targetB.Cell) is not { } group
				|| !kanbanGet(group.Settings.owner, out _, out _, out int mss) || mss <= 0) return;
			int cap = Math.Min(thing.def.stackLimit, mss), room = cap;
			foreach (var t in map.thingGrid.ThingsListAt(job.targetB.Cell))
				if (t != thing && t.CanStackWith(thing) && t.stackCount < cap)
				{
					room = cap - t.stackCount;
					break;
				}
			if (room < count) countToDrop.SetValue(driver, room);
		}
	}

	// ---- Hauler's Dream: a destroyed thing left in a pawn's tracked list crashes every unload job --------------
	// With "closest destination unload order" on (default), HD's FirstUnloadableThing asks vanilla for a storage
	// destination for every tracked thing (ResolvedDestinationDistanceSq) before it checks that the thing is still
	// in the inventory. A destroyed minified thing has no inner thing, so vanilla ThingFilter.Allows throws; the job
	// dies in its second toil, HD queues the next unload, and the pawn flips between standing and unloading with a
	// "Cannot unload inventory" alert (2026-12-08, Walt, 107 jobs, after hauling [AV] mechanoid crates). HD's own
	// prune (GetHashSet: RemoveWhere null or Destroyed) left that entry in place for a reason not found, so the
	// set is rebuilt when RemoveWhere misses one; the log line says which of the two happened.
	[StaticConstructorOnStartup]
	static class HdUnloadDeadEntries
	{
		static HdUnloadDeadEntries()
		{
			var first = Harmony3StrictCompatMod.Target("HaulersDream.JobDriver_UnloadHauledInventory:FirstUnloadableThing");
			Harmony3StrictCompatMod.Target("HaulersDream.JobDriver_UnloadHauledInventory:ResolvedDestinationDistanceSq"); // fingerprint only: the lookup that throws
			if (first == null) return;
			new Harmony("sammael.harmony3strictcompat").Patch(first, prefix: new HarmonyMethod(typeof(HdUnloadDeadEntries), nameof(Drop)));
		}

		static bool Dead(Thing t) => t == null || t.Destroyed || t is MinifiedThing { InnerThing: null };

		static void Drop(JobDriver __instance, HashSet<Thing> carried)
		{
			if (carried == null) return;
			List<Thing> dead = null;
			foreach (var t in carried)
				if (Dead(t)) (dead ??= new List<Thing>()).Add(t);
			if (dead == null) return;
			int removed = carried.RemoveWhere(Dead);
			if (removed < dead.Count)
			{
				var live = new List<Thing>();
				foreach (var t in carried)
					if (!Dead(t)) live.Add(t);
				carried.Clear();
				carried.UnionWith(live);
			}
			// ToString, not Label: a minified thing's label reads its inner thing.
			var names = string.Join(", ", dead.ConvertAll(t => t == null ? "null" : $"{t} (destroyed={t.Destroyed})"));
			Log.Message($"[Harmony3StrictCompat] Hauler's Dream: dropped {dead.Count} dead tracked item(s) of {__instance.pawn?.LabelShort} before unloading: {names}; plain removal took {removed}");
		}
	}

	// ---- Kanban Stockpile Continue: similar stack limit shuttles unstackable meals in and out -----------------
	// Kanban's accept check counts "similar stacks" with CanStackWith; its "remove excess" job counts stacks per
	// def + stuff. Vanilla refuses to merge same-def meals whose ingredients differ in food kind or merge tags
	// (meat / vegetarian, insect meat ...). A storage with a similar stack limit therefore accepts a third fine
	// meal stack as "not similar", remove-excess carries it out as "over the limit", and the next haul brings it
	// back: a pawn runs the same meals between the capped fridge and the next storage. The accept check now counts
	// like the removal does: every other stack of the same def and stuff. Topping up a stack that can absorb the
	// item is a separate Kanban path and still works.
	// That top-up path had its own hole (2026-11-22, a steel shelf set to 1 stack holding 750 + 698): once a
	// storage holds more stacks than its limit, remove-excess hauls the surplus stack out one carry load at a
	// time, which leaves it partial, and the accept check lets any partial stack in the cell be topped up without
	// asking the limit. One pawn carries 75 out, the next brings 75 back: 71 deliveries to one shelf in 12
	// minutes, with free-space readings of 75, 73 and 52. Kanban's accept check and its haul count clamp both ask
	// KSUtil.CanStackIntoExistingAt first; that now answers "no" while the storage already holds more stacks of
	// the item's def and stuff than its limit, which sends the accept check to its similar stack count, where it
	// refuses. Remove-excess then drains the surplus and the storage settles. A thing that already lies in that
	// storage is exempt: moving or merging inside it adds no stack. How an extra stack gets in (two haulers
	// approved for the same partial stack) is not closed here; it is carried out once instead of forever.
	[StaticConstructorOnStartup]
	static class KanbanSimilarStackCount
	{
		static readonly HdKanbanStackCap.KanbanGet settings;
		static bool reported, toppedUp;

		static KanbanSimilarStackCount()
		{
			var count = Harmony3StrictCompatMod.Target("KanbanStockpileContinue.KSUtil:CountStoredSimilarStacks");
			Harmony3StrictCompatMod.Target("KanbanStockpileContinue.KSUtil:IsSimilarStack");    // fingerprint only: the two rules that disagree
			Harmony3StrictCompatMod.Target("KanbanStockpileContinue.KSUtil:BuildSslExcessSet");
			if (count == null) return;
			var harmony = new Harmony("sammael.harmony3strictcompat");
			harmony.Patch(count, postfix: new HarmonyMethod(typeof(KanbanSimilarStackCount), nameof(CountSameDef)));
			var topUp = Harmony3StrictCompatMod.Target("KanbanStockpileContinue.KSUtil:CanStackIntoExistingAt");
			var get = Harmony3StrictCompatMod.Target("KanbanStockpileContinue.KanbanStockpileAPI:TryGetSettings");
			Harmony3StrictCompatMod.Target("KanbanStockpileContinue.StoreUtility_NoStorageBlockersIn_Patch:Postfix");   // fingerprint only: the accept check that asks topUp first
			if (topUp == null || get == null) return;
			settings = (HdKanbanStackCap.KanbanGet)get.CreateDelegate(typeof(HdKanbanStackCap.KanbanGet));
			harmony.Patch(topUp, postfix: new HarmonyMethod(typeof(KanbanSimilarStackCount), nameof(NoTopUpOverLimit)));
			// The absorb prefix is only fingerprinted: it is why a stack at its Kanban size can be left out below.
			if (Harmony3StrictCompatMod.Target("KanbanStockpileContinue.KSUtil:TryGetStackRefillThresholdDesired") is { } wish
				&& Harmony3StrictCompatMod.Target("KanbanStockpileContinue.ThingUtility_TryAbsorbStackNumToTake_Patch:Prefix") != null)
				harmony.Patch(wish, postfix: new HarmonyMethod(typeof(KanbanSimilarStackCount), nameof(TopUpBesideFullStack)));
		}

		// Two or more stacks allowed with a stack size below the item's own stack limit (2026-11-22: steel, limit
		// 750, shelf set to 2 stacks of 500, stuck at 500 + 240 and 500 + 205). Kanban's top-up wish for a cell is
		// the smallest wish of every stack of that kind below the item's stack limit, because it cannot choose
		// which stack absorbs the delivery. A stack sitting at the Kanban size is below the item's limit, wishes 0
		// and wins, so the cell wants nothing and the later stacks keep only their first delivery. Kanban's own
		// absorb patch refuses to add to a stack at its size, so such a stack has no say: when the wish came out
		// as 0, it is taken again over the stacks still below their Kanban size. Refill threshold as in Kanban.
		static void TopUpBesideFullStack(IntVec3 cell, SlotGroup slotGroup, Map map, Thing thing, ref int numDesired, bool __result)
		{
			if (!__result || numDesired > 0 || slotGroup == null
				|| !settings(slotGroup.Settings.owner, out int srt, out _, out int mss) || mss <= 0 || mss >= thing.def.stackLimit) return;
			int wish = int.MaxValue;
			var things = map.thingGrid.ThingsListAt(cell);
			for (int i = 0; i < things.Count; i++)
			{
				var t = things[i];
				if (!t.def.EverStorable(false) || !t.CanStackWith(thing)) continue;
				int size = Math.Min(t.def.stackLimit, mss);
				if (t.stackCount >= size) continue;
				wish = Math.Min(wish, t.stackCount * 100L > (long)size * srt ? 0 : size - t.stackCount);
			}
			if (wish == int.MaxValue || wish <= 0) return;
			numDesired = wish;
			if (toppedUp) return;
			toppedUp = true;
			Log.Message($"[Harmony3StrictCompat] Kanban: {slotGroup.parent} may take {wish} more {thing.def.defName} into a partial stack beside one already at its stack size of {mss}");
		}

		static void NoTopUpOverLimit(IntVec3 c, Map map, Thing thing, ref bool __result)
		{
			if (!__result || map.haulDestinationManager.SlotGroupAt(c) is not { } group
				|| !settings(group.Settings.owner, out _, out int ssl, out _) || ssl <= 0) return;
			if (thing.Spawned && thing.Map == map && map.haulDestinationManager.SlotGroupAt(thing.Position) == group) return;
			int stacks = 0;
			var cells = group.CellsList;
			for (int i = 0; i < cells.Count; i++)
			{
				var things = map.thingGrid.ThingsListAt(cells[i]);
				for (int j = 0; j < things.Count; j++)
				{
					var t = things[j];
					if (t == thing || t.def != thing.def || t.Stuff != thing.Stuff || ++stacks <= ssl) continue;
					__result = false;
					if (!reported)
					{
						reported = true;
						Log.Message($"[Harmony3StrictCompat] Kanban: {group.parent} holds more than its {ssl} allowed stack(s) of {thing.def.defName}; nothing is added until the surplus is hauled out");
					}
					return;
				}
			}
		}

		static void CountSameDef(SlotGroup slotGroup, Map map, Thing thing, int max, ref int __result)
		{
			if (__result >= max || thing == null || !thing.def.EverStorable(false)) return;
			int stacks = 0;
			var cells = slotGroup.CellsList;
			for (int i = 0; i < cells.Count; i++)
			{
				var things = map.thingGrid.ThingsListAt(cells[i]);
				for (int j = 0; j < things.Count; j++)
				{
					var t = things[j];
					if (t == thing || t.def != thing.def || t.Stuff != thing.Stuff || ++stacks < max) continue;
					__result = stacks;
					return;
				}
			}
			if (stacks > __result) __result = stacks;
		}
	}

	// ---- Ritual sacrifice of an innocent prisoner is not an "execution of an innocent" ------------------------
	// Vanilla records ExecutedPrisoner / ExecutedPrisonerInnocent for a ritual sacrifice like for any execution, so
	// an ideoligion with a sacrifice ritual and "Execution: horrible if innocent" hates its own moral guide for
	// holding the ritual (-30 opinion from every member, mood hits). Alpha Memes' heart extraction also kills with
	// plain Cut damage instead of ExecutionCut, so the same death counts a second time as a prisoner who died
	// through neglect (InnocentPrisonerDied, another -15). While the killer is in a ritual: an innocent prisoner's
	// death records no execution events, and the death thoughts see execution damage, as vanilla sacrifice passes.
	// Guilty prisoners and executions outside rituals are unchanged. Only vanilla methods are patched; if Alpha
	// Memes switches to ExecutionCut the second half becomes a no-op.
	[StaticConstructorOnStartup]
	static class RitualSacrificeIsNoExecution
	{
		static RitualSacrificeIsNoExecution()
		{
			var harmony = new Harmony("sammael.harmony3strictcompat");
			harmony.Patch(AccessTools.Method(typeof(ThoughtUtility), nameof(ThoughtUtility.GiveThoughtsForPawnExecuted)),
				prefix: new HarmonyMethod(typeof(RitualSacrificeIsNoExecution), nameof(SkipInnocentInRitual)));
			harmony.Patch(AccessTools.Method(typeof(PawnDiedOrDownedThoughtsUtility), nameof(PawnDiedOrDownedThoughtsUtility.TryGiveThoughts),
					new[] { typeof(Pawn), typeof(DamageInfo?), typeof(PawnDiedOrDownedThoughtsKind) }),
				prefix: new HarmonyMethod(typeof(RitualSacrificeIsNoExecution), nameof(RitualKillIsExecutionDamage)));
		}

		static bool InRitual(Pawn pawn) => pawn?.GetLord()?.LordJob is LordJob_Ritual;

		static bool SkipInnocentInRitual(Pawn victim, Pawn executioner)
		{
			if (!victim.RaceProps.Humanlike || !victim.IsPrisoner || victim.guilt.IsGuilty || !InRitual(executioner)) return true;
			if (executioner.Faction != null) executioner.Faction.lastExecutionTick = Find.TickManager.TicksGame;
			return false;
		}

		static void RitualKillIsExecutionDamage(Pawn victim, ref DamageInfo? dinfo, PawnDiedOrDownedThoughtsKind thoughtsKind)
		{
			if (thoughtsKind != PawnDiedOrDownedThoughtsKind.Died || dinfo is not { } d || d.Def.execution
				|| !victim.IsPrisonerOfColony || !InRitual(d.Instigator as Pawn)) return;
			d.Def = DamageDefOf.ExecutionCut;
			dinfo = d;
		}
	}

	// ---- Gatherings: RimPacts' expo party host, and why a gathering was called off ---------------------------
	// RimPacts' ForceExpoParty makes the first spawned colonist that is not downed or in a mental state the party
	// organizer. Vanilla calls a party off when its organizer leaves it, and a pawn whose schedule forbids
	// recreation (or who is asleep, starving, bleeding ...) leaves on its next think: "The party has been called
	// off." a moment after it started, with no reason. Pick the organizer by vanilla's own rules
	// (GatheringsUtility.FindRandomGatheringOrganizer), fall back to RimPacts' choice when nobody qualifies, let the
	// host of any gathering stay through its own schedule, and append the reason to every called-off message.
	[StaticConstructorOnStartup]
	static class GatheringCalledOffReason
	{
		static readonly AccessTools.FieldRef<LordJob_Joinable_Gathering, GatheringDef> gatheringDef =
			AccessTools.FieldRefAccess<LordJob_Joinable_Gathering, GatheringDef>("gatheringDef");

		static GatheringCalledOffReason()
		{
			var harmony = new Harmony("sammael.harmony3strictcompat");
			harmony.Patch(AccessTools.Method(typeof(TransitionAction_Message), nameof(TransitionAction_Message.DoAction)),
				prefix: new HarmonyMethod(typeof(GatheringCalledOffReason), nameof(AppendReason)));
			harmony.Patch(AccessTools.Method(typeof(LordJob_Joinable_Gathering), nameof(LordJob_Joinable_Gathering.VoluntaryJoinPriorityFor)),
				postfix: new HarmonyMethod(typeof(GatheringCalledOffReason), nameof(HostIgnoresSchedule)));
			var force = Harmony3StrictCompatMod.Target("RimPacts.WorldComponent_RimPacts:ForceExpoParty");
			if (force != null)
				harmony.Patch(force, transpiler: new HarmonyMethod(typeof(GatheringCalledOffReason), nameof(VanillaOrganizer)));
		}

		static IEnumerable<CodeInstruction> VanillaOrganizer(IEnumerable<CodeInstruction> instructions)
		{
			bool done = false;
			foreach (var code in instructions)
			{
				// the first FirstOrDefault(colonists, predicate) picks the organizer, the second one a guest
				if (!done && code.operand is MethodInfo { Name: "FirstOrDefault" } m && m.GetParameters().Length == 2
					&& m.GetParameters()[1].ParameterType == typeof(Predicate<Pawn>))
				{
					code.opcode = OpCodes.Call;
					code.operand = AccessTools.Method(typeof(GatheringCalledOffReason), nameof(PickOrganizer));
					done = true;
				}
				yield return code;
			}
			if (!done)
				Log.Error("[Harmony3StrictCompat] RimPacts ForceExpoParty: organizer pick not found, expo party host fix skipped");
		}

		static Pawn PickOrganizer(IEnumerable<Pawn> colonists, Predicate<Pawn> rimPacts)
		{
			var all = colonists.Where(p => rimPacts(p)).ToList();
			return all.Where(p => p.DevelopmentalStage.Adult() && !p.InBed() && p.GetLord() == null
					&& GatheringsUtility.ShouldPawnKeepGathering(p, GatheringDefOf.Party)
					&& GatheringsUtility.PawnCanStartOrContinueGathering(p)).RandomElementWithFallback()
				?? all.FirstOrDefault();
		}

		// A party lasts 2-6 hours, but the host's schedule is only checked when it starts: a host whose block turns
		// to work or sleep leaves, and vanilla calls the whole party off. The host keeps hosting through its own
		// schedule; every other reason to leave (asleep, starving, bleeding ...) still applies.
		static void HostIgnoresSchedule(LordJob_Joinable_Gathering __instance, Pawn p, ref float __result)
		{
			if (__result > 0f || p != __instance.Organizer || __instance.lord?.ownedPawns.Contains(p) != true) return;
			var def = gatheringDef(__instance);
			if (def == null || !def.respectTimetable || p.timetable == null || p.timetable.CurrentAssignment.allowJoy) return;
			if (!GatheringsUtility.ShouldGuestKeepAttendingGathering(p) || __instance.Spot.IsForbidden(p)) return;
			if (p.health.hediffSet.hediffs.Any(h => h.def.blocksSocialInteraction)) return;
			__result = VoluntarilyJoinableLordJobJoinPriorities.SocialGathering;
		}

		// The called-off transition ends the lord, so the changed text is never shown twice.
		static void AppendReason(TransitionAction_Message __instance, Transition trans)
		{
			if (__instance.type == MessageTypeDefOf.NegativeEvent && !__instance.message.NullOrEmpty()
				&& trans.target?.lord?.LordJob is LordJob_Joinable_Gathering job)
				__instance.message = __instance.message.TrimEnd('.') + ": " + Reason(job, trans.target.lord.Map) + ".";
		}

		// Mirrors LordJob_Joinable_Gathering.ShouldBeCalledOff and VoluntaryJoinPriorityFor, in their order.
		static string Reason(LordJob_Joinable_Gathering job, Map map)
		{
			if (map != null && !GatheringsUtility.AcceptableGameConditionsToContinueGathering(map)) return "the colony is in danger";
			var p = job.Organizer;
			if (p == null) return "someone attending died";
			string host = "the host " + p.LabelShort + " ";
			if (p.Dead) return host + "died";
			if (!p.Spawned) return host + "is gone";
			if (p.Downed) return host + "is downed";
			if (p.Drafted) return host + "was drafted";
			if (p.InMentalState) return host + "is in a mental state (" + p.MentalStateDef.label + ")";
			if (p.health.hediffSet.BleedRateTotal > 0f) return host + "is bleeding";
			if (!GatheringsUtility.PawnCanStartOrContinueGathering(p)) return host + "cannot host a gathering (prisoner, slave, blood loss ...)";
			var def = gatheringDef(job);
			if (def != null && def.respectTimetable && p.timetable != null && !p.timetable.CurrentAssignment.allowJoy)
				return host + "is scheduled for " + p.timetable.CurrentAssignment.label;
			if (p.needs?.food != null && p.needs.food.Starving) return host + "is starving";
			if (p.needs?.rest != null && (int)p.needs.rest.CurCategory >= 3) return host + "is exhausted";
			if (p.health.hediffSet.HasTendableNonInjuryNonMissingPartHediff()) return host + "needs treatment";
			if (p.health.hediffSet.InLabor()) return host + "is in labor";
			if (!p.Awake()) return host + "fell asleep";
			if (job.Spot.IsForbidden(p)) return "the spot is forbidden to the host " + p.LabelShort;
			var blocker = p.health.hediffSet.hediffs.FirstOrDefault(h => h.def.blocksSocialInteraction);
			if (blocker != null) return host + "has " + blocker.def.label;
			return host + "left for something more important, or someone attending died";
		}
	}

	// ---- VTE Variations "choose graphic" on Adaptive Storage furniture ---------------------------------------
	// Reel's Expanded Storage rebuilds VFE furniture (wardrobe, royal dresser) as Adaptive Storage buildings. ASF
	// hides the base graphic, draws the texture from the def's GraphicsDef instead and caches it until its renderer
	// is dirtied. VEF's CompRandomBuildingGraphic (VTE Variations' choose / randomize graphic) only swaps
	// Thing.graphicInt, so nothing changes on screen, not even after reload. For ASF defs that carry the VEF comp: a
	// GraphicsDef layer whose texture is one of the comp's variants draws the chosen variant (same graphic class,
	// shader, size and colours), and ChangeGraphic marks the renderer dirty. Every other building is untouched.
	[StaticConstructorOnStartup]
	static class VefGraphicOnAdaptiveStorage
	{
		static readonly HashSet<ThingDef> defs = new();
		static Type compType;
		static MethodInfo rendererOf, parentOf, setDirty;
		static AccessTools.FieldRef<object, string> multiPath, singlePath;
		static AccessTools.FieldRef<object, List<string>> variants;

		static VefGraphicOnAdaptiveStorage()
		{
			var change = Harmony3StrictCompatMod.Target("VEF.Buildings.CompRandomBuildingGraphic:ChangeGraphic");
			var getGraphic = Harmony3StrictCompatMod.Target("AdaptiveStorage.StorageGraphicWorker:GetGraphicFor");
			if (change == null || getGraphic == null) return;
			compType = change.DeclaringType;
			var asfThing = AccessTools.TypeByName("AdaptiveStorage.ThingClass");
			var renderer = AccessTools.TypeByName("AdaptiveStorage.StorageRenderer");
			var propsType = AccessTools.TypeByName("VEF.Buildings.CompProperties_RandomBuildingGraphic");
			rendererOf = asfThing == null ? null : AccessTools.PropertyGetter(asfThing, "Renderer");
			parentOf = renderer == null ? null : AccessTools.PropertyGetter(renderer, "Parent");
			setDirty = renderer == null ? null : AccessTools.Method(renderer, "SetAllPrintDatasDirty");
			if (rendererOf == null || parentOf == null || setDirty == null || propsType == null
				|| AccessTools.Field(compType, "newGraphicPath") == null || AccessTools.Field(compType, "newGraphicSinglePath") == null
				|| AccessTools.Field(propsType, "randomGraphics") == null)
			{
				Log.Error("[Harmony3StrictCompat] Adaptive Storage or VEF members renamed: its mod updated, VTE Variations graphic fix for storage furniture skipped");
				return;
			}
			multiPath = AccessTools.FieldRefAccess<string>(compType, "newGraphicPath");
			singlePath = AccessTools.FieldRefAccess<string>(compType, "newGraphicSinglePath");
			variants = AccessTools.FieldRefAccess<List<string>>(propsType, "randomGraphics");
			foreach (var def in DefDatabase<ThingDef>.AllDefsListForReading)
				if (def.thingClass != null && asfThing.IsAssignableFrom(def.thingClass) && def.comps.Any(propsType.IsInstanceOfType))
					defs.Add(def);
			if (defs.Count == 0) return;
			var harmony = new Harmony("sammael.harmony3strictcompat");
			harmony.Patch(getGraphic, postfix: new HarmonyMethod(typeof(VefGraphicOnAdaptiveStorage), nameof(UseChosenVariant)) { uncheckedReferenceBinding = true });
			harmony.Patch(change, postfix: new HarmonyMethod(typeof(VefGraphicOnAdaptiveStorage), nameof(Redraw)));
		}

		static ThingComp CompOf(ThingWithComps thing)
		{
			foreach (var comp in thing.AllComps)
				if (compType.IsInstanceOfType(comp)) return comp;
			return null;
		}

		// __1 is the StorageRenderer, typed object because this assembly does not reference ASF.
		static void UseChosenVariant(object __1, ref Graphic __result)
		{
			if (__result == null || __1 == null) return;
			if (parentOf.Invoke(__1, null) is not ThingWithComps parent || !defs.Contains(parent.def)) return;
			if (CompOf(parent) is not { } comp) return;
			var chosen = multiPath(comp);
			if (chosen.NullOrEmpty()) chosen = singlePath(comp);
			if (chosen.NullOrEmpty() || chosen == __result.path) return;
			var options = variants(comp.props);
			if (options == null || !options.Contains(__result.path) || !options.Contains(chosen)) return;
			__result = GraphicDatabase.Get(__result.GetType(), chosen, __result.Shader, __result.drawSize, __result.color,
				__result.colorTwo, __result.data, __result.data?.shaderParameters);
		}

		static void Redraw(ThingComp __instance)
		{
			var parent = __instance.parent;
			if (parent == null || !parent.Spawned || !defs.Contains(parent.def)) return;
			if (rendererOf.Invoke(parent, null) is not { } renderer) return;
			setDirty.Invoke(renderer, null);
			parent.DirtyMapMesh(parent.Map);
		}
	}

	// ---- Vanilla: stale hypothermia / heatstroke on reused world pawns --------------------------------------
	// Hypothermia and heatstroke have no comps, death chance or hediff givers, so WorldPawns mothballs a pawn that
	// carries them, and a mothballed pawn only ages (Pawn.TickMothballed). The hediff stays frozen until the pawn
	// is reused, possibly a year later: a trade caravan or visitor group then arrives with a member above 15% and
	// leaves at once "because of dangerous temperature" (Trigger_PawnExperiencingDangerousTemperatures), even at
	// a comfortable 16 C. Off the map vanilla treats a pawn as warm (HediffGiver_Hypothermia/Heat recover when it
	// is not spawned), so apply that same recovery for the mothballed time. Caravan members are never mothballed;
	// their hediffs keep ticking as before.
	[StaticConstructorOnStartup]
	static class MothballedTemperatureRecovery
	{
		static readonly HediffDef hypothermicSlowdown = DefDatabase<HediffDef>.GetNamedSilentFail("HypothermicSlowdown");

		static MothballedTemperatureRecovery()
		{
			new Harmony("sammael.harmony3strictcompat").Patch(AccessTools.Method(typeof(Pawn), nameof(Pawn.TickMothballed)),
				postfix: new HarmonyMethod(typeof(MothballedTemperatureRecovery), nameof(Recover)));
		}

		static void Recover(Pawn __instance, int interval)
		{
			var hediffs = __instance.health?.hediffSet?.hediffs;
			if (hediffs == null) return;
			for (int i = hediffs.Count - 1; i >= 0; i--)
			{
				var h = hediffs[i];
				if (h.def != HediffDefOf.Hypothermia && h.def != HediffDefOf.Heatstroke && h.def != hypothermicSlowdown) continue;
				// Vanilla off-map step, once per 60-tick giver interval.
				float severity = h.Severity;
				for (int n = interval / 60; n > 0 && severity > 0f; n--)
					severity -= Mathf.Clamp(severity * 0.027f, 0.0015f, 0.015f);
				if (severity <= 0f)
					__instance.health.RemoveHediff(h);
				else
					h.Severity = severity;
			}
		}
	}

	// ---- Catalog Tab (Colony Tabs Framework) + UI Rethemed: the "C" jump button ----
	// Colony Tabs Framework draws each registered info button (Catalog Tab's "C": open this thing in the catalog)
	// from two postfixes, as its own box at the game's coordinates:
	//  - Inspect pane (InfoButtons.DrawInspect, after DoInspectPaneButtons): UI Rethemed - Colonist Card runs that
	//    method for its card header and moves only Widgets.ButtonImage buttons into its 24 px slots, so the box
	//    stayed at the game's spot, between and under the slotted buttons.
	//  - Info card (InfoButtons.DrawCard, after Dialog_InfoCard.DoWindowContents): UI Rethemed - Info Card draws the
	//    whole window itself, so the box landed on the themed title text. That title bar is also a drag grip that
	//    uses the mouse-down (InfoCardWindow.Grip) before the postfix runs, so the click never reached the button.
	// While UI Rethemed is drawing, the framework's own draw is skipped and each shown button is drawn as a UI
	// Rethemed header button holding its letter: in the card header's next slot, and left of the info card's title
	// tools (Compare, materials, back), which are drawn before the grip. A click goes through the framework's own
	// InfoButtons.Press. With the theming off (setting, failsafe) the framework draws as before.
	static class CatalogButtonsInUir
	{
		struct Button
		{
			public string key, letter;
			public Func<ThingDef, bool> shows;
			public Func<ThingDef, string> tip;
		}

		static FieldInfo registered;
		static object readFrom;
		static Button[] buttons = [];
		static Func<string, ThingDef, bool, bool> press;
		static Func<Thing, ThingDef> defFor;
		static Func<Rect, Texture, Color, string, string, float, bool> headerButton;
		static Action<Rect, string, TextAnchor, Color, GameFont> label;
		static Func<Color> hoverFill, textDim;
		static Action<Action> later;
		static Func<Window, bool> cardThemed;
		static AccessTools.FieldRef<Dialog_InfoCard, Thing> cardThing;
		static AccessTools.FieldRef<Dialog_InfoCard, Def> cardDef;
		static Rect titleRoom;

		// A lookup that throws (an update adds an overload) must not end the mod constructor: on 2026-11-22 an
		// ambiguous HeaderButton lookup here did, and the add-on DLLs then failed to load too.
		internal static void Init(Harmony harmony)
		{
			try { Apply(harmony); }
			catch (Exception e) { Log.Error("[Harmony3StrictCompat] Catalog button in UI Rethemed not applied: " + e); }
		}

		static void Apply(Harmony harmony)
		{
			var kit = AccessTools.TypeByName("DOORAJP.ColonyKit.InfoButtons");
			var theme = AccessTools.TypeByName("UIRethemed.Core.Theme");
			if (kit == null || theme == null) return;
			registered = AccessTools.Field(kit, "buttons");
			press = Bind<Func<string, ThingDef, bool, bool>>(AccessTools.Method(kit, "Press", [typeof(string), typeof(ThingDef), typeof(bool)]));
			defFor = Bind<Func<Thing, ThingDef>>(AccessTools.Method(kit, "DefFor", [typeof(Thing)]));
			headerButton = Bind<Func<Rect, Texture, Color, string, string, float, bool>>(AccessTools.Method("UIRethemed.Core.CoreWidgets:HeaderButton", [typeof(Rect), typeof(Texture), typeof(Color), typeof(string), typeof(string), typeof(float)]));
			label = Bind<Action<Rect, string, TextAnchor, Color, GameFont>>(AccessTools.Method(theme, "Label", [typeof(Rect), typeof(string), typeof(TextAnchor), typeof(Color), typeof(GameFont)]));
			hoverFill = Bind<Func<Color>>(AccessTools.PropertyGetter(theme, "HighlightGray"));
			textDim = Bind<Func<Color>>(AccessTools.PropertyGetter(theme, "TextDim"));
			later = Bind<Action<Action>>(AccessTools.Method("UIRethemed.Core.Failsafe:Later", [typeof(Action)]));
			if (registered == null || press == null || defFor == null || headerButton == null || label == null || hoverFill == null || textDim == null || later == null)
			{
				Log.Error("[Harmony3StrictCompat] Catalog button in UI Rethemed: Colony Tabs Framework or UI Rethemed - Core no longer has what this fix calls, not applied");
				return;
			}
			if (Harmony3StrictCompatMod.uirccThemingHeader != null && Harmony3StrictCompatMod.Target("DOORAJP.ColonyKit.InfoButtons:DrawInspect") is { } drawInspect)
				harmony.Patch(drawInspect, prefix: new HarmonyMethod(typeof(CatalogButtonsInUir), nameof(InspectInHeaderSlots)));
			var themed = Harmony3StrictCompatMod.Target("UIRethemed.InfoCard.InfoCardWindow:Themed");
			var titleTools = Harmony3StrictCompatMod.Target("UIRethemed.InfoCard.InfoCardWindow:TitleTools");
			if (themed == null || titleTools == null || Harmony3StrictCompatMod.Target("DOORAJP.ColonyKit.InfoButtons:DrawCard") is not { } drawCard) return;
			cardThemed = Bind<Func<Window, bool>>(themed);
			cardThing = AccessTools.FieldRefAccess<Dialog_InfoCard, Thing>("thing");
			cardDef = AccessTools.FieldRefAccess<Dialog_InfoCard, Def>("def");
			if (cardThemed == null)
			{
				Log.Error("[Harmony3StrictCompat] Catalog button in UI Rethemed: InfoCardWindow.Themed changed its signature, info card part not applied");
				return;
			}
			harmony.Patch(drawCard, prefix: new HarmonyMethod(typeof(CatalogButtonsInUir), nameof(CardNotThemed)));
			harmony.Patch(titleTools, postfix: new HarmonyMethod(typeof(CatalogButtonsInUir), nameof(CardTitleTools)));
		}

		// Null when the method is gone or its signature changed.
		static T Bind<T>(MethodInfo method) where T : Delegate =>
			method == null ? null : Delegate.CreateDelegate(typeof(T), method, throwOnBindFailure: false) as T;

		// The framework replaces its button array on every Register, so the typed copy is rebuilt only then.
		static Button[] Buttons()
		{
			var now = registered.GetValue(null);
			if (now == readFrom) return buttons;
			readFrom = now;
			var list = new List<Button>();
			foreach (var b in (Array)now)
			{
				var t = b.GetType();
				list.Add(new Button
				{
					key = (string)AccessTools.Field(t, "key").GetValue(b),
					letter = (string)AccessTools.Field(t, "letter").GetValue(b),
					shows = (Func<ThingDef, bool>)AccessTools.Field(t, "shows").GetValue(b),
					tip = (Func<ThingDef, string>)AccessTools.Field(t, "tip").GetValue(b),
				});
			}
			return buttons = list.ToArray();
		}

		static void Draw(ThingDef def, bool fromCard, Func<Rect> slot)
		{
			if (def == null) return;
			foreach (var b in Buttons())
			{
				bool shown;
				try { shown = b.shows(def); }
				catch { shown = false; }
				if (!shown) continue;
				Rect rect = slot();
				bool over = Mouse.IsOver(rect);
				string tip = null;
				if (over && b.tip != null)
					try { tip = b.tip(def); }
					catch { }
				bool clicked = headerButton(rect, null, hoverFill(), null, tip, 16f);
				label(rect, b.letter, TextAnchor.MiddleCenter, over ? Color.white : textDim(), GameFont.Small);
				if (!clicked) continue;
				Verse.Sound.SoundStarter.PlayOneShotOnCamera(SoundDefOf.Tick_High);
				string key = b.key;
				later(() => press(key, def, fromCard));   // closes the card / switches the main tab: after the draw, as UI Rethemed does
			}
		}

		// Prefix on InfoButtons.DrawInspect.
		static bool InspectInHeaderSlots()
		{
			if (!Harmony3StrictCompatMod.uirccThemingHeader()) return true;
			if (Find.Selector.NumSelected == 1)
				Draw(defFor(Find.Selector.SingleSelectedThing), false, Harmony3StrictCompatMod.uirccNextSlot);
			return false;
		}

		// Prefix on InfoButtons.DrawCard.
		static bool CardNotThemed(Dialog_InfoCard card) => !cardThemed(card);

		// Postfix on InfoCardWindow.TitleTools. Its result is the room left of its own tools; they go right to left
		// from its right edge, 24 px each with a 4 px gap, and so do these.
		// ponytail: only checks that the first button fits; a second registered button could run under a long title.
		static void CardTitleTools(Dialog_InfoCard card, ref Rect __result)
		{
			if (__result.width < 28f) return;
			var thing = cardThing(card);
			titleRoom = __result;
			Draw(thing != null ? defFor(thing) : cardDef(card) as ThingDef, true, NextTitleSlot);
			__result = titleRoom;
		}

		static Rect NextTitleSlot()
		{
			var slot = new Rect(titleRoom.xMax - 24f, Mathf.Round(titleRoom.center.y - 12f), 24f, 24f);
			titleRoom.xMax = slot.x - 4f;
			return slot;
		}
	}

	// ---- Character Development: "live in a new settlement" is fulfilled for the pawns who settle ----------------
	// Its postfix on SettleUtility.AddNewHome completes the want for every player pawn spawned on any map and in
	// any caravan, wherever the new settlement is. A gravship landing on an empty tile calls AddNewHome while the
	// crew is still held inside the Gravship object (on no map, in no caravan), so the crew got nothing and the
	// pawns left on a kept map got the want (seen 2026-11-22: a child on the home map, which Vanilla Gravship
	// Expanded keeps after takeoff; any second colony does the same). The want now goes to the player pawns at
	// the new settlement's tile: on its map, in a caravan standing on it, or aboard a gravship landing on it.
	static class NewSettlementWantForSettlers
	{
		static Func<Pawn, bool> canHaveWants;
		static MethodInfo checkWants;
		static object newSettlement;

		internal static void Init(Harmony harmony)
		{
			var utility = AccessTools.TypeByName("WantsAndQuirks.WantsAndQuirksUtility");
			var context = AccessTools.TypeByName("WantsAndQuirks.WantWorkerContext");
			var trigger = AccessTools.TypeByName("WantsAndQuirks.WantTriggerType");
			if (utility == null || context == null || trigger == null) return;
			var canHave = AccessTools.Method(utility, "CanHaveWants", [typeof(Pawn)]);
			checkWants = AccessTools.Method(utility, "CheckWants", [typeof(Pawn), context]);
			var triggerType = AccessTools.Field(context, "triggerType");
			if (canHave == null || checkWants == null || triggerType == null || !Enum.IsDefined(trigger, "NewSettlement"))
			{
				Log.Error("[Harmony3StrictCompat] Character Development's want API changed: redo the new settlement want fix");
				return;
			}
			if (Harmony3StrictCompatMod.Target("WantsAndQuirks.SettleUtility_AddNewHome_Patch:Postfix") is not { } theirs
				|| Harmony3StrictCompatMod.Target("RimWorld.Planet.SettleUtility:AddNewHome") is not { } addNewHome) return;
			canHaveWants = (Func<Pawn, bool>)canHave.CreateDelegate(typeof(Func<Pawn, bool>));
			newSettlement = Activator.CreateInstance(context);
			triggerType.SetValue(newSettlement, Enum.Parse(trigger, "NewSettlement"));
			harmony.Patch(theirs, prefix: new HarmonyMethod(typeof(NewSettlementWantForSettlers), nameof(Skip)));
			harmony.Patch(addNewHome, postfix: new HarmonyMethod(typeof(NewSettlementWantForSettlers), nameof(Settled)));
		}

		static bool Skip() => false;

		static void Settled(PlanetTile tile, Faction faction)
		{
			if (faction != Faction.OfPlayer) return;
			foreach (var pawn in Settlers(tile))
				if (canHaveWants(pawn)) checkWants.Invoke(null, [pawn, newSettlement]);
		}

		// A list, not a lazy sequence: completing a want can spawn or change things.
		internal static List<Pawn> Settlers(PlanetTile tile)
		{
			var settlers = new List<Pawn>();
			foreach (var map in Find.Maps)
				if (map.Tile == tile) settlers.AddRange(map.mapPawns.SpawnedPawnsInFaction(Faction.OfPlayer));
			foreach (var worldObject in Find.WorldObjects.AllWorldObjects)
			{
				if (worldObject is Caravan caravan && caravan.Faction == Faction.OfPlayer && caravan.Tile == tile)
					settlers.AddRange(caravan.PawnsListForReading);
				else if (worldObject is Gravship flying && flying.destinationTile == tile)
					AddCrew(settlers, flying);
			}
			// A gravship that lands through the landing designator is no world object at that point.
			if (Current.Game.Gravship is { } gravship && gravship.destinationTile == tile)
				AddCrew(settlers, gravship);
			return settlers;
		}

		static void AddCrew(List<Pawn> settlers, Gravship gravship)
		{
			foreach (var pawn in gravship.Pawns)
				if (pawn.Faction == Faction.OfPlayer && !settlers.Contains(pawn)) settlers.Add(pawn);
		}
	}

	// ---- Kanban Stockpile Continue: storage settings without an owner no longer share one Kanban slot -----------
	// Kanban keeps its three numbers (refill threshold, similar stack limit, max stack size) per owner key, and
	// every StorageSettings object that has no owner falls back to the single key "___clipboard": the real
	// copy/paste clipboard, but also every def's default storage settings, a frame's settings, an auto-rebuild
	// blueprint's settings and a flying gravship's stockpiles and storage groups. A new storage blueprint copies
	// from its def's defaults, so it read that slot: after one Copy (or one frame built from a configured
	// blueprint) every storage built afterwards started with those numbers, e.g. 1 stack / 500 (seen 2026-11-22,
	// together with sarcophagi, biosculpter pods and mortars carrying Kanban numbers nobody set). The slot also
	// went into every ownerless settings node of the save, so it survived a reload, and gravship stockpiles all
	// took the numbers of the one copied last. Each ownerless object now gets a key of its own in both places
	// Kanban uses the fallback (its CopyFrom hook and its ExposeData postfix): def defaults carry no Kanban
	// numbers, and clipboard, frame and gravship copies each carry only what was copied into them.
	// Ceiling: Kanban's table keeps the entry of an ownerless object that is gone (a finished frame) until the next
	// game load; a few ints each. Give the key object a finalizer queue if that ever matters.
	static class KanbanOwnerlessSettings
	{
		static readonly System.Runtime.CompilerServices.ConditionalWeakTable<StorageSettings, string> keys = new();
		static int next;

		internal static void Init(Harmony harmony)
		{
			foreach (string name in new[] { "KanbanStockpileContinue.StorageSettings_CopyFrom_Patch:CopyFrom", "KanbanStockpileContinue.StorageSettings_ExposeData_Patch:Postfix" })
				if (Harmony3StrictCompatMod.Target(name) is { } method)
					harmony.Patch(method, transpiler: new HarmonyMethod(typeof(KanbanOwnerlessSettings), nameof(OwnKeyPerObject)));
		}

		internal static string Key(StorageSettings settings) =>
			settings == null ? "___clipboard" : keys.GetValue(settings, _ => "___ownerless" + ++next);

		// Kanban writes: OwnerKey(settings?.owner) ?? "___clipboard". The string load becomes Key(settings), with
		// the same argument load that fed the owner read just before it.
		static IEnumerable<CodeInstruction> OwnKeyPerObject(IEnumerable<CodeInstruction> instructions, MethodBase original)
		{
			var codes = instructions.ToList();
			var owner = AccessTools.Field(typeof(StorageSettings), "owner");
			int load = -1, done = 0;
			for (int i = 0; i < codes.Count; i++)
			{
				if (codes[i].LoadsField(owner)) load = i - 1;
				else if (codes[i].opcode == OpCodes.Ldstr && codes[i].operand as string == "___clipboard" && load >= 0 && codes[load].IsLdarg())
				{
					codes[i].opcode = codes[load].opcode;
					codes[i].operand = codes[load].operand;
					codes.Insert(++i, new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(KanbanOwnerlessSettings), nameof(Key))));
					done++;
				}
			}
			int expected = original.Name == "CopyFrom" ? 2 : 1;
			if (done != expected)
				Log.Error($"[Harmony3StrictCompat] Kanban {original.DeclaringType?.Name}.{original.Name} shape changed ({done} clipboard key fallbacks, expected {expected}): ownerless storage settings still share one Kanban slot");
			return codes;
		}
	}

	// ---- IMPACT - Combat Overhaul: the per-shot damage floor is scaled by rate of fire ----------------------------
	// IMPACT's weapon equalization clamps every ranged weapon's damage per projectile onto a band per tech tier
	// (spacer 20 to 36) and looks at neither burst size nor cycle time. A weapon balanced as many weak hits is
	// lifted to the floor on every hit: Sparkling Worlds' Bulletstorm (3 damage, ten shots a second) became 20
	// damage and 200 damage per second; Apex Mechanoids' Beam Witherer (1 damage, 15-shot burst) became 20 x 15
	// and took a fully armored colonist to 1 torso hit point in one burst (seen 2026-11-23). The floor now stands
	// for damage per second of fire: a weapon firing more than ReferenceShotsPerSecond gets the floor divided by
	// its rate, never below the damage its own mod gave it. Weapons at or below that rate, the upper clamp, armor
	// penetration, range and projectile speed stay as IMPACT set them. Turret guns are skipped (IMPACT leaves
	// their damage alone). A projectile shared by several weapons takes the fastest of them.
	// A weapon whose own mod gave it a third of the tier floor or less is not lifted at all: damage is not what it
	// is for. That covers the non-lethal and utility guns (VWE Non-Lethal's dart gun 3, a tranquilizer blowgun 3,
	// Sparkling Worlds' pain gun 1, EMP and toxin dart guns, Eltex psycaster guns 6), which IMPACT turned into
	// 12 to 26 damage weapons, and the many-weak-hits designs above (Beam Witherer back to 1 per hit).
	// Rate = burst / (warmup + cooldown + time between burst shots), from the def; the shooter's aiming and
	// cooldown factors are not in it.
	// A file named "weaponsurvey.on" in the mod folder writes every equalized weapon to Logs/impact_weapons.tsv.
	static class ImpactFloorByFireRate
	{
		const float ReferenceShotsPerSecond = 1f;
		const int TokenDamageDivisor = 3;
		static readonly Dictionary<ProjectileProperties, int> original = new();
		static readonly AccessTools.FieldRef<ProjectileProperties, int> damageBase = AccessTools.FieldRefAccess<ProjectileProperties, int>("damageAmountBase");
		static MethodInfo shouldEqualize, getClamps, tierOf;
		static string modRoot;

		internal static void Init(Harmony harmony, string root)
		{
			if (Harmony3StrictCompatMod.Target("Impact.WeaponEqualizer:Run") is not { } run) return;
			Harmony3StrictCompatMod.Target("Impact.WeaponEqualizer:Equalize");
			shouldEqualize = Harmony3StrictCompatMod.Target("Impact.WeaponEqualizer:ShouldEqualize");
			getClamps = Harmony3StrictCompatMod.Target("Impact.WeaponEqualizer:GetClamps");
			tierOf = AccessTools.Method(run.DeclaringType, "TierOf");
			if (shouldEqualize == null || getClamps == null || tierOf == null || getClamps.GetParameters().Length != 7)
			{
				Log.Error("[Harmony3StrictCompat] IMPACT's weapon equalizer changed: redo the rate of fire floor");
				return;
			}
			modRoot = root;
			harmony.Patch(run, prefix: new HarmonyMethod(typeof(ImpactFloorByFireRate), nameof(Before)),
				postfix: new HarmonyMethod(typeof(ImpactFloorByFireRate), nameof(After)));
		}

		static IEnumerable<(ThingDef def, VerbProperties verb, ProjectileProperties projectile)> Weapons()
		{
			foreach (var def in DefDatabase<ThingDef>.AllDefsListForReading)
			{
				if (!def.IsRangedWeapon || def.Verbs.NullOrEmpty()) continue;
				var verb = def.Verbs.Find(v => v.isPrimary) ?? def.Verbs[0];
				if (verb.defaultProjectile?.projectile is { } projectile) yield return (def, verb, projectile);
			}
		}

		internal static float ShotsPerSecond(int burst, float warmup, float cooldown, int ticksBetweenBurstShots)
		{
			burst = Math.Max(burst, 1);
			return burst / Math.Max(warmup + cooldown + (burst - 1) * ticksBetweenBurstShots / 60f, 0.01f);
		}

		// The floor a weapon firing this fast gets; the result never drops below the weapon's own damage.
		internal static int ScaledFloor(int ownDamage, int floor, float shotsPerSecond) =>
			ownDamage * TokenDamageDivisor <= floor ? ownDamage
			: shotsPerSecond <= ReferenceShotsPerSecond ? Math.Max(ownDamage, floor)
			: Math.Max(ownDamage, Mathf.RoundToInt(floor * ReferenceShotsPerSecond / shotsPerSecond));

		static void Before()
		{
			original.Clear();
			foreach (var (_, _, projectile) in Weapons())
				if (!original.ContainsKey(projectile)) original[projectile] = projectile.GetDamageAmount(1f, null);
		}

		static void After()
		{
			try
			{
				Apply();
			}
			catch (Exception e)
			{
				Log.Error("[Harmony3StrictCompat] IMPACT rate of fire floor failed; weapons keep IMPACT's values: " + e);
			}
			original.Clear();
		}

		static void Apply()
		{
			// Cases as their mods ship them: fail loudly if the rule stops giving these.
			// Bulletstorm, Beam Witherer, dart gun (kept), a slow 9 damage spacer gun (lifted), a 12 damage 4 shots a second one.
			if (ScaledFloor(3, 20, ShotsPerSecond(1, 0.05f, 0.05f, 0)) != 3 || ScaledFloor(1, 20, ShotsPerSecond(15, 2f, 3f, 10)) != 1
				|| ScaledFloor(3, 12, ShotsPerSecond(1, 3f, 4.5f, 0)) != 3 || ScaledFloor(9, 20, ShotsPerSecond(1, 1f, 1.5f, 0)) != 20
				|| ScaledFloor(12, 20, 4f) != 12 || ScaledFloor(8, 20, 2f) != 10)
				throw new InvalidOperationException("rate of fire floor self-check failed");
			// Per projectile: floor of the first weapon using it (the one IMPACT clamped it for), fastest rate of all.
			var floors = new Dictionary<ProjectileProperties, int>();
			var rates = new Dictionary<ProjectileProperties, float>();
			var rows = new List<(ThingDef def, VerbProperties verb, ProjectileProperties projectile, object tier, float rate, int equalized)>();
			foreach (var (def, verb, projectile) in Weapons())
			{
				if (!(bool)shouldEqualize.Invoke(null, [verb]) || !original.ContainsKey(projectile)) continue;
				if (def.weaponTags != null && def.weaponTags.Contains("TurretGun")) continue;
				object tier = tierOf.Invoke(null, [def]);
				float rate = ShotsPerSecond(verb.burstShotCount, verb.warmupTime, def.GetStatValueAbstract(StatDefOf.RangedWeapon_Cooldown), verb.ticksBetweenBurstShots);
				if (!floors.ContainsKey(projectile))
				{
					object[] clamps = [tier, 0, 0, 0f, 0f, 0f, 0f];
					getClamps.Invoke(null, clamps);
					floors[projectile] = (int)clamps[1];
				}
				rates[projectile] = rates.TryGetValue(projectile, out float fastest) ? Math.Max(fastest, rate) : rate;
				rows.Add((def, verb, projectile, tier, rate, projectile.GetDamageAmount(1f, null)));
			}
			int raised = 0, scaled = 0, token = 0;
			string worst = null;
			float worstFactor = 1f;
			foreach (var pair in floors)
			{
				var projectile = pair.Key;
				int own = original[projectile], now = projectile.GetDamageAmount(1f, null);
				if (now <= own) continue;
				raised++;
				int wanted = ScaledFloor(own, pair.Value, rates[projectile]);
				if (wanted >= now) continue;
				damageBase(projectile) = wanted;
				if (own * TokenDamageDivisor <= pair.Value) token++;
				else scaled++;
				if ((float)now / wanted > worstFactor)
				{
					worstFactor = (float)now / wanted;
					var row = rows.Find(r => r.projectile == projectile);
					worst = $"{row.def.label}: {own} of its own, IMPACT {now}, now {wanted} at {rates[projectile]:0.#} shots a second";
				}
			}
			Log.Message($"[Harmony3StrictCompat] IMPACT weapon floor: {raised} projectiles were lifted to their tier's damage floor, {token} with a third of the floor or less of their own keep their own damage, {scaled} fire faster than {ReferenceShotsPerSecond:0.#} shot a second and got the floor divided by their rate"
				+ (worst == null ? "" : $" (largest change: {worst})"));
			if (File.Exists(Path.Combine(modRoot, "weaponsurvey.on"))) WriteSurvey(rows);
		}

		static void WriteSurvey(List<(ThingDef def, VerbProperties verb, ProjectileProperties projectile, object tier, float rate, int equalized)> rows)
		{
			var text = new StringBuilder("defName\tlabel\tmod\ttier\tburst\twarmup\tcooldown\tticksBetween\tshotsPerSecond\townDamage\timpactDamage\tfinalDamage\townDps\timpactDps\tfinalDps\tpenetration\trange\n");
			var culture = System.Globalization.CultureInfo.InvariantCulture;
			foreach (var r in rows)
			{
				int own = original[r.projectile], final = r.projectile.GetDamageAmount(1f, null);
				text.Append(string.Join("\t", r.def.defName, r.def.label, r.def.modContentPack?.Name, r.tier, r.verb.burstShotCount,
					r.verb.warmupTime.ToString("0.##", culture), r.def.GetStatValueAbstract(StatDefOf.RangedWeapon_Cooldown).ToString("0.##", culture),
					r.verb.ticksBetweenBurstShots, r.rate.ToString("0.##", culture), own, r.equalized, final,
					(own * r.rate).ToString("0.#", culture), (r.equalized * r.rate).ToString("0.#", culture), (final * r.rate).ToString("0.#", culture),
					r.projectile.GetArmorPenetration().ToString("0.##", culture), r.verb.range.ToString("0.#", culture))).Append('\n');
			}
			string path = Path.Combine(GenFilePaths.SaveDataFolderPath, "Logs", "impact_weapons.tsv");
			File.WriteAllText(path, text.ToString());
			Log.Message($"[Harmony3StrictCompat] IMPACT weapon survey: {rows.Count} weapons written to {path} (remove weaponsurvey.on from the mod folder to turn off)");
		}
	}
	// ---- Pawn generation: babies get no gear --------------------------------------------------------------------
	// PawnGenerator.GenerateGearFor has no age check: a baby is generated with whatever its pawn kind carries. The
	// vanilla baby sources use kinds that give a baby nothing usable, but Real Faction Guest swaps the kind of the
	// Biotech pod crash baby for one of its faction's kinds: on 2026-11-30 a newborn Tribesperson arrived with a
	// tranquilizer blowgun equipped (and a refused tuque, with a warning in the log). A baby has no Gear tab, so
	// the weapon could not even be seen or dropped there. Real Faction Guest (DLL of 2026-12-15) skips Newborn
	// requests, but the pod crash asks for DevelopmentalStage.Baby. The three gear generators now skip babies. Patched
	// one by one, not on GenerateGearFor: that one is a three-line private method a caller may inline.
	static class NoGearForBabies
	{
		internal static void Init(Harmony harmony)
		{
			var skip = new HarmonyMethod(typeof(NoGearForBabies), nameof(NotBaby));
			foreach (var name in new[] { "RimWorld.PawnApparelGenerator:GenerateStartingApparelFor", "RimWorld.PawnInventoryGenerator:GenerateInventoryFor", "RimWorld.PawnWeaponGenerator:TryGenerateWeaponFor" })
				if (Harmony3StrictCompatMod.Target(name) is { } generator) harmony.Patch(generator, prefix: skip);
		}

		static bool NotBaby(Pawn __0) => !__0.DevelopmentalStage.Baby(); // by position: the three generators name the pawn differently
	}

	// ---- Real Faction Guest: a humanlike kind stays humanlike ----------------------------------------------------------
	// For a modded faction and a vanilla kind, the mod's GeneratePawn prefix takes the faction kind nearest in combat
	// power from the faction's group makers, mechanoids and animals included (its other branch, for factionless
	// refugees, does filter on humanlike). Rimsenal Spacer lists mechanoids among its fighters, so a requested
	// Villager (Mo'Events "Tribal aid", 2026-12-17) arrived as a downed Mech_Psiloid nobody can treat. When the swap
	// turns a humanlike kind into another race, the nearest humanlike non-trader kind of the faction is used instead,
	// or the requested kind when the faction has none.
	static class RfgHumanlikeKindStays
	{
		static bool logged;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("raceQuestPawn.PawnGenerator_GeneratePawn:Prefix") is { } swap)
				harmony.Patch(swap, prefix: new HarmonyMethod(typeof(RfgHumanlikeKindStays), nameof(Remember)),
					postfix: new HarmonyMethod(typeof(RfgHumanlikeKindStays), nameof(KeepHumanlike)));
		}

		static void Remember(ref PawnGenerationRequest request, out PawnKindDef __state) => __state = request.KindDef;

		static void KeepHumanlike(ref PawnGenerationRequest request, PawnKindDef __state)
		{
			var swapped = request.KindDef;
			if (swapped == __state || __state?.RaceProps?.Humanlike != true || swapped?.RaceProps == null || swapped.RaceProps.Humanlike) return;
			request.KindDef = NearestHumanlike(request.Faction?.def, __state);
			if (logged) return;
			logged = true;
			Log.Message($"[Harmony3StrictCompat] Real Faction Guest: {__state.defName} of {request.Faction?.Name} would have become {swapped.defName}; using {request.KindDef.defName}");
		}

		internal static PawnKindDef NearestHumanlike(FactionDef faction, PawnKindDef wanted)
		{
			var best = wanted;
			float bestGap = float.MaxValue;
			if (faction?.pawnGroupMakers == null) return best;
			foreach (var maker in faction.pawnGroupMakers)
				foreach (var option in maker.options.Concat(maker.traders).Concat(maker.guards))
				{
					var kind = option.kind;
					if (kind?.RaceProps?.Humanlike != true || kind.trader) continue;
					float gap = Mathf.Abs(kind.combatPower - wanted.combatPower);
					if (gap < bestGap) { best = kind; bestGap = gap; }
				}
			return best;
		}
	}

	// ---- Mo'Events: "Tribal aid" comes from a tribe ---------------------------------------------------------------------
	// The letter says one of the tribes sent an injured friend, but the worker asks for any non-hostile faction of
	// Neolithic tech or higher (the argument is a minimum), hidden and defeated ones included. The pick is now a
	// visible, undefeated, humanlike faction of Neolithic tech or lower; with none, the event does not fire.
	static class MoTribalAidFromTribe
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("MoreIncidents.MOIncidentWorker_PodCrashTribal:TryExecuteWorker") is { } worker)
				harmony.Patch(worker, prefix: new HarmonyMethod(typeof(MoTribalAidFromTribe), nameof(NeedsTribe)),
					transpiler: new HarmonyMethod(typeof(MoTribalAidFromTribe), nameof(PickTribe)));
		}

		static bool NeedsTribe(ref bool __result) => Tribe(null, false, false, false, TechLevel.Undefined) != null || (__result = false);

		static IEnumerable<CodeInstruction> PickTribe(IEnumerable<CodeInstruction> instructions)
		{
			var pick = AccessTools.Method(typeof(FactionManager), nameof(FactionManager.RandomNonHostileFaction));
			int found = 0;
			foreach (var instruction in instructions)
			{
				if (instruction.Calls(pick))
				{
					found++;
					yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(MoTribalAidFromTribe), nameof(Tribe))).WithLabels(instruction.labels);
				}
				else yield return instruction;
			}
			if (found != 1) Log.Error($"[Harmony3StrictCompat] Mo'Events tribal aid: expected one RandomNonHostileFaction call, found {found}");
		}

		// Same parameters as FactionManager.RandomNonHostileFaction, so it can stand in for the call.
		static Faction Tribe(FactionManager manager, bool allowHidden, bool allowDefeated, bool allowNonHumanlike, TechLevel minTechLevel)
		{
			Find.FactionManager.AllFactionsListForReading.Where(f => !f.IsPlayer && !f.Hidden && !f.defeated && !f.temporary && f.def.humanlikeFaction
				&& f.def.techLevel != TechLevel.Undefined && f.def.techLevel <= TechLevel.Neolithic && !f.HostileTo(Faction.OfPlayer)).TryRandomElement(out var tribe);
			return tribe;
		}
	}

	// Vanilla Landmarks Expanded volcano (mutator VEE_Volcano) fills most of the map with lava. A quest site placed
	// on such a tile generates its structure inside the lava: it burns down and cannot be reached. With Odyssey a
	// site quest requires a landmark tile half the time (selectLandmarkChance 0.5) and picks at random among the
	// landmark tiles 7-27 tiles away, so a base with volcanoes nearby gets them again and again (seen three times
	// in a row with the Alpha Books ruined library). Site tile search now rejects volcano tiles, unless the quest
	// names the landmarks it wants.
	static class NoSitesOnVolcano
	{
		internal static void Init(Harmony harmony)
		{
			var args = new[] { typeof(PlanetTile).MakeByRefType(), typeof(PlanetTile), typeof(int), typeof(int), typeof(bool), typeof(List<LandmarkDef>), typeof(float), typeof(bool), typeof(TileFinderMode), typeof(bool), typeof(bool), typeof(PlanetLayer), typeof(Predicate<PlanetTile>) };
			if (Harmony3StrictCompatMod.Target("RimWorld.Planet.TileFinder:TryFindNewSiteTile", args: args) is { } find)
				harmony.Patch(find, prefix: new HarmonyMethod(typeof(NoSitesOnVolcano), nameof(Prefix)));
		}

		static void Prefix(List<LandmarkDef> allowedLandmarks, ref Predicate<PlanetTile> validator)
		{
			if (!allowedLandmarks.NullOrEmpty()) return;
			var inner = validator;
			validator = tile => !tile.Tile.Mutators.Any(m => m.defName == "VEE_Volcano") && (inner == null || inner(tile));
		}
	}

	// Vanilla Expanded Framework ability auto-cast: its postfix on Pawn.TryGetAttackVerb offers an auto-cast ability
	// as the attack verb when Ability.AICanUseOn(target) says yes, and that only compares hostility with the
	// ability's isPositive flag. Starting the cast then goes through Ability.CreateCastJob, which asks every
	// ability extension Valid(targets, throwMessages: true). A target the ability cannot affect (seen 2026-11-30:
	// Horaxian necropaths re-casting a fear psycast on allies already in VPE_Flee) fails there: no job starts, the
	// caster asks again next tick, and each try shows "X is mentally broken." with the reject sound to the player,
	// for casters that are not theirs. AICanUseOn now also asks the extensions, without messages, so such an
	// ability is not offered and the caster uses another attack. VEF is not referenced, hence the reflection.
	// ponytail: MethodInfo.Invoke per offered ability and attack-verb query; build delegates if it shows in a profile.
	static class VefAutoCastValidTarget
	{
		static MethodInfo extensions, valid;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("VEF.Abilities.Ability:AICanUseOn", optional: true) is not { } canUse) return;
			extensions = AccessTools.PropertyGetter(canUse.DeclaringType, "AbilityModExtensions");
			valid = AccessTools.Method(AccessTools.TypeByName("VEF.Abilities.AbilityExtension_AbilityMod"), "Valid", new[] { typeof(GlobalTargetInfo[]), canUse.DeclaringType, typeof(bool) });
			if (extensions == null || valid == null)
			{
				Log.Error("[Harmony3StrictCompat] VEF Ability.AbilityModExtensions / AbilityExtension_AbilityMod.Valid not found: auto-cast target check left as it is");
				return;
			}
			harmony.Patch(canUse, postfix: new HarmonyMethod(typeof(VefAutoCastValidTarget), nameof(AlsoValid)));
		}

		static void AlsoValid(object __instance, Thing target, ref bool __result)
		{
			if (!__result || target?.MapHeld == null) return;
			var args = new object[] { new GlobalTargetInfo[] { target }, __instance, false };
			foreach (var extension in (IEnumerable)extensions.Invoke(__instance, null))
				if (!(bool)valid.Invoke(extension, args))
				{
					__result = false;
					return;
				}
		}
	}

	// Hospitality (Continued): every 2,500 ticks its map component turns each humanlike pawn of a non-hostile
	// faction that has no lord into a guest ("X became a guest", visitor lord for half a day to a day). Meant for
	// a rescued or recovered pawn in the colony, but it runs on every map. Seen 2026-11-30: allies of a distress
	// call were pulled into the Anomaly labyrinth by the obelisk (the teleport drops their lord) and became hotel
	// guests in there. The check now only runs on a player home map.
	static class HospitalityRogueGuestsHomeOnly
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("Hospitality.Utilities.GuestUtility:CheckForRogueGuests", optional: true) is { } check)
				harmony.Patch(check, prefix: new HarmonyMethod(typeof(HospitalityRogueGuestsHomeOnly), nameof(HomeOnly)));
		}

		static bool HomeOnly(Map map) => map.IsPlayerHome;
	}

	// Vanilla Races Expanded - Hussars, gene Dutiful ("never breaks down when drafted"): its prefix on
	// MentalStateHandler.TryStartMentalState blocks every mental state on a drafted carrier, stores it
	// (Gene_Dutiful.RegisterMentalState) and starts it again at undraft. A psycast gives a state with its own
	// short duration (forceRecoverAfterTicks, set by the caster's code right after a successful start). The
	// replay has no such duration, so the state runs for the def's full time. Seen 2026-11-30: enemy Word of Fear
	// (300 ticks x psychic sensitivity, 0 for this psychically deaf hussar) came back at undraft as 8,000-12,000
	// ticks of fleeing, long after the fight. Psycast-caused states are no longer stored: still blocked while
	// drafted, nothing replayed.
	static class DutifulDropsPsycastStates
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("VREHussars.Gene_Dutiful:RegisterMentalState", optional: true) is { } register)
				harmony.Patch(register, prefix: new HarmonyMethod(typeof(DutifulDropsPsycastStates), nameof(NotPsycast)));
		}

		static bool NotPsycast(bool causedByPsycast) => !causedByPsycast;
	}

	// Better Distress Call: its own labyrinth (map generator LabyrinthSpecial) sends everyone back to
	// SpecialLabyrinthMapComponent.sourceMap when the inner obelisk is activated. That field is set on teleport-in
	// and is not saved (ExposeData leaves it out), and unlike vanilla there is no fallback to the outer obelisk's
	// map or a home map. After a save and load with pawns inside, activating the obelisk does nothing, forever
	// (seen 2026-11-30, three activations). A missing source map is now filled in before the closing teleport:
	// the pocket map's own saved source map, else a player home map.
	// Second gap, same symptom without any load: the arrival cell must pass Reachability.CanReachColony, and on a
	// map with a parent faction (a quest site: "House of By'loef distress signal") that asks for a cell that reaches
	// a pawn or building of THAT faction, not the player's. With the site's people dead or gone no cell passes and
	// the teleport quits silently on every try. A cell that reaches a player pawn or building now passes too.
	static class BdcLabyrinthExitAfterLoad
	{
		static FieldInfo sourceMap;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("BetterDistressCall.Varieties.SpecialLabyrinthMapComponent:TeleportPawnsClosing", optional: true) is not { } closing) return;
			sourceMap = AccessTools.Field(closing.DeclaringType, "sourceMap");
			if (sourceMap?.FieldType != typeof(Map))
			{
				Log.Error("[Harmony3StrictCompat] Better Distress Call SpecialLabyrinthMapComponent.sourceMap not found: labyrinth exit after load left as it is");
				return;
			}
			harmony.Patch(closing, prefix: new HarmonyMethod(typeof(BdcLabyrinthExitAfterLoad), nameof(FillSourceMap)));
			if (Harmony3StrictCompatMod.Target("BetterDistressCall.Varieties.SpecialLabyrinthMapComponent:IsValidTeleportCell", optional: true) is { } validCell)
				harmony.Patch(validCell, postfix: new HarmonyMethod(typeof(BdcLabyrinthExitAfterLoad), nameof(OrReachesPlayer)));
		}

		static void FillSourceMap(MapComponent __instance)
		{
			if (sourceMap.GetValue(__instance) is Map known && Find.Maps.Contains(known)) return;
			var back = (__instance.map.Parent as PocketMapParent)?.sourceMap;
			if (back == null || !Find.Maps.Contains(back)) back = Find.Maps.FirstOrDefault(m => m.IsPlayerHome);
			if (back != null) sourceMap.SetValue(__instance, back);
		}

		static void OrReachesPlayer(IntVec3 pos, Map dest, ref bool __result)
		{
			if (__result || pos.Fogged(dest) || !pos.Standable(dest)) return;
			foreach (var pawn in dest.mapPawns.SpawnedPawnsInFaction(Faction.OfPlayer))
				if (pawn.CanReach(pos, PathEndMode.OnCell, Danger.Deadly)) { __result = true; return; }
			var doors = TraverseParms.For(TraverseMode.PassDoors);
			foreach (var building in dest.listerBuildings.allBuildingsColonist)
				if (dest.reachability.CanReach(pos, building, PathEndMode.Touch, doors)) { __result = true; return; }
		}
	}

	// Colony Manager Redux + gravship (user request 2026-11-30: manager jobs live on the home map only, the AI
	// manager runs them, the gravship should be left alone).
	//  - Once Power Management is researched the mod creates a Power job on every map. Its own "auto-suspend on
	//    non-home maps" rule treats any map with the player's grav engine as home, so every landing site gets an
	//    active Power job. Nothing there ever runs it (no manager building), and after a day the alert "Manager
	//    jobs are not updating" shows while that map is viewed. The auto-created job now starts suspended on
	//    every map whose world object is not a player home; suspended jobs are ignored by the alert and can be
	//    resumed from the Overview tab. Jobs created before this fix are suspended when their map loads (the
	//    Power tab is disabled on a map without a powered manager building, so the player cannot reach them).
	//    "Player home" means a player Settlement (2026-12-05): the first test (player faction + canBePlayerHome)
	//    also passed for every claimed space map, since vanilla ClaimableSpace (all asteroids) can be a player
	//    home, so a second gravship (Gravship Fleet) parked at an asteroid field kept an active Power job.
	//  - Every launch confirmation carried "no manager database on the ship: jobs of this map will not be brought
	//    over" whenever the launch map had any job, that Power job included. Not bringing jobs along is what the
	//    user wants; the mod has no switch for the line. Removed.
	static class ColonyManagerGravshipNags
	{
		static PropertyInfo suspended, unused, tracker, jobList;

		internal static void Init(Harmony harmony)
		{
			var me = typeof(ColonyManagerGravshipNags);
			if (Harmony3StrictCompatMod.Target("ColonyManagerRedux.Managers.ManagerTab_Power:AddAutoCreatedJob", optional: true) is { } autoJob)
			{
				suspended = AccessTools.Property(AccessTools.TypeByName("ColonyManagerRedux.ManagerJob"), "IsSuspended");
				if (suspended?.CanWrite == true && autoJob.GetParameters()[0].ParameterType.IsSubclassOf(typeof(MapComponent)))
				{
					harmony.Patch(autoJob, postfix: new HarmonyMethod(me, nameof(SuspendAwayFromHome)));
					var manager = autoJob.GetParameters()[0].ParameterType;
					unused = AccessTools.Property(suspended.DeclaringType, "IsUnusedAutoCreatedJob");
					tracker = AccessTools.Property(manager, "JobTracker");
					jobList = tracker == null ? null : AccessTools.Property(tracker.PropertyType, "JobList");
					if (unused != null && jobList != null && Harmony3StrictCompatMod.Target("ColonyManagerRedux.Manager:FinalizeInit", optional: true) is { } finalize)
						harmony.Patch(finalize, postfix: new HarmonyMethod(me, nameof(SuspendExistingAwayFromHome)));
					else
						Log.Error("[Harmony3StrictCompat] Colony Manager Redux IsUnusedAutoCreatedJob / JobTracker.JobList / Manager.FinalizeInit not found: existing Power jobs on landing sites left as they are");
				}
				else
					Log.Error("[Harmony3StrictCompat] Colony Manager Redux ManagerJob.IsSuspended / AddAutoCreatedJob(Manager, ...) not as expected: Power job on landing sites left as it is");
			}
			if (Harmony3StrictCompatMod.Target("ColonyManagerRedux.RimWorld_GravshipUtility_PreLaunchConfirmation:AddColonyManagerReduxLaunchConfirmationText", optional: true) is { } launchText)
				harmony.Patch(launchText, prefix: new HarmonyMethod(me, nameof(NoLaunchLine)));
		}

		static bool Home(Map map) => map.Parent is Settlement settlement && settlement.Faction == Faction.OfPlayer;

		static void SuspendAwayFromHome(MapComponent __0, object __result)
		{
			if (__result != null && !Home(__0.map)) suspended.SetValue(__result, true);
		}

		static void SuspendExistingAwayFromHome(MapComponent __instance)
		{
			if (Home(__instance.map)) return;
			foreach (var job in (IEnumerable)jobList.GetValue(tracker.GetValue(__instance)))
				if ((bool)unused.GetValue(job)) suspended.SetValue(job, true);
		}

		static bool NoLaunchLine(TaggedString __0, ref TaggedString __result)
		{
			__result = __0;
			return false;
		}
	}

	// Compositable Loadouts: its loadout node hangs on the Humanlike_PostDuty hook, which comes after the
	// high-priority lord duties but before the medium-priority ones (rituals, parties: duty hook MediumPriority).
	// Whenever a ritual spectator's short spectate job ends and the loadout wants a change (a newly crafted,
	// better piece of apparel), the pawn walks off to fetch and wear it in the middle of the ritual. Seen
	// 2026-11-30: a child left an anima tree linking for a new vacsuit. Vanilla's own apparel optimisation sits
	// below those duties. The loadout node now gives no job while the pawn has a medium-priority duty; the change
	// happens once the ritual ends.
	static class LoadoutNotDuringRitual
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("Inventory.ThinkNode_LoadoutRealisation:TryIssueJobPackage", optional: true) is { } loadout)
				harmony.Patch(loadout, prefix: new HarmonyMethod(typeof(LoadoutNotDuringRitual), nameof(DutyFirst)));
		}

		static bool DutyFirst(Pawn pawn, ref ThinkResult __result)
		{
			if (pawn.mindState?.duty?.def.hook != ThinkTreeDutyHook.MediumPriority) return true;
			__result = ThinkResult.NoJob;
			return false;
		}
	}

	// UI Rethemed widgets for the Assign table fixes below, resolved once at startup. Ready stays false without
	// UIR's Assign module. Init only keeps delegates: a UIR static read here would load textures off the main thread.
	static class UirAssign
	{
		internal static bool Ready;
		internal static Func<bool> On;
		internal static Func<Rect, string, Texture, Color?, bool, string, GameFont, string, bool, bool, bool> Button;
		internal static Func<string, Texture2D> Icon;
		internal static Action<Rect, string, Color, GameFont, TextAnchor> Line;
		internal static Func<Color> Green, Dim;

		internal static void Init()
		{
			var on = AccessTools.PropertyGetter(AccessTools.TypeByName("UIRethemed.Assign.AssignTab"), "On");
			if (on == null) return;
			var theme = AccessTools.TypeByName("UIRethemed.Core.Theme");
			MethodInfo[] api =
			[
				Harmony3StrictCompatMod.Target("UIRethemed.Core.CoreWidgets:Button"),
				Harmony3StrictCompatMod.Target("UIRethemed.Core.CoreWidgets:Icon"),
				AccessTools.Method("UIRethemed.Core.CoreWidgets:Line", [typeof(Rect), typeof(string), typeof(Color), typeof(GameFont), typeof(TextAnchor)]),
				AccessTools.PropertyGetter(theme, "HighlightGreen"),
				AccessTools.PropertyGetter(theme, "TextDim"),
			];
			if (Array.IndexOf(api, null) >= 0)
			{
				Log.Error("[Harmony3StrictCompat] UIR Assign: a UI Rethemed - Core widget the Assign table fixes draw with no longer exists; those fixes are off");
				return;
			}
			On = (Func<bool>)on.CreateDelegate(typeof(Func<bool>));
			Button = (Func<Rect, string, Texture, Color?, bool, string, GameFont, string, bool, bool, bool>)api[0].CreateDelegate(
				typeof(Func<Rect, string, Texture, Color?, bool, string, GameFont, string, bool, bool, bool>));
			Icon = (Func<string, Texture2D>)api[1].CreateDelegate(typeof(Func<string, Texture2D>));
			Line = (Action<Rect, string, Color, GameFont, TextAnchor>)api[2].CreateDelegate(typeof(Action<Rect, string, Color, GameFont, TextAnchor>));
			Green = (Func<Color>)api[3].CreateDelegate(typeof(Func<Color>));
			Dim = (Func<Color>)api[4].CreateDelegate(typeof(Func<Color>));
			Ready = true;
		}

		internal static bool IconButton(Rect rect, string icon, string tip, string tipTitle, bool enabled = true, bool on = false) =>
			Button(rect, null, Icon(icon), null, enabled, tip, GameFont.Small, tipTitle, on, false);
	}

	// ---- Smart Medicine x UI Rethemed - Assign (personal tweak): Stock Up column in place of Carry -------------
	// The Assign tab's vanilla "Carry" column (how much medicine a pawn keeps) is superseded here by Smart
	// Medicine's Stock Up, which UIR only shows in the Gear tab. Patches/Assign_StockUpColumn.xml swaps the Carry
	// column for this one when both mods are active: copy, paste and open-settings icon buttons per colonist,
	// calling Smart Medicine's own methods (the same ones UIR's GearStockDef names). Carry's batch and paint
	// cells in UIR's table go with the column; the vanilla medicine count stays reachable in the Gear tab.
	// Smart Medicine's window closes itself in WindowUpdate unless its pawn is the single selected thing (it is
	// made for the Gear tab); the window opened from this column skips that check and stays until closed.
	public class PawnColumnWorker_StockUp : PawnColumnWorker
	{
		static Action<Pawn> copy, paste;
		static Func<Pawn> copied;
		static ConstructorInfo dialog;
		static Window opened;

		internal static void Init(Harmony harmony)
		{
			var utility = AccessTools.TypeByName("SmartMedicine.StockUpUtility");
			if (utility == null) return;
			var update = Harmony3StrictCompatMod.Target("SmartMedicine.Dialog_StockUp:WindowUpdate");
			var copyMethod = AccessTools.Method(utility, "StockUpCopySettings");
			var pasteMethod = AccessTools.Method(utility, "StockUpPasteSettings");
			var copiedMethod = AccessTools.Method(utility, "CopiedPawn");
			var window = AccessTools.Constructor(AccessTools.TypeByName("SmartMedicine.Dialog_StockUp"), [typeof(Pawn)]);
			if (copyMethod == null || pasteMethod == null || copiedMethod == null || window == null || update == null)
			{
				Log.Error("[Harmony3StrictCompat] Smart Medicine: a Stock Up method no longer exists; the Assign tab's Stock Up column stays empty");
				return;
			}
			copy = (Action<Pawn>)copyMethod.CreateDelegate(typeof(Action<Pawn>));
			paste = (Action<Pawn>)pasteMethod.CreateDelegate(typeof(Action<Pawn>));
			copied = (Func<Pawn>)copiedMethod.CreateDelegate(typeof(Func<Pawn>));
			dialog = window;
			harmony.Patch(update, prefix: new HarmonyMethod(typeof(PawnColumnWorker_StockUp), nameof(NotOpenedHere)));
		}

		// Skipping the original also skips Window.WindowUpdate, which only keeps an ambient sound going; this window has none.
		static bool NotOpenedHere(Window __instance) => __instance != opened;

		public override void DoHeader(Rect rect, PawnTable table)
		{
			if (UirAssign.Ready && UirAssign.On())
				UirAssign.Line(new Rect(rect.x, rect.yMax - 24f, rect.width, 24f), def.LabelCap, UirAssign.Dim(), GameFont.Small, TextAnchor.MiddleCenter);
			else
				base.DoHeader(rect, table);
		}

		// Same places as the loadout column beside it: copy, paste, and the window button at the right edge.
		public override void DoCell(Rect rect, Pawn pawn, PawnTable table)
		{
			if (dialog == null || !UirAssign.Ready || !pawn.IsFreeColonist || pawn.Dead || pawn.inventory == null) return;
			bool over = Mouse.IsOver(rect);
			var from = copied();
			float y = rect.y + 3f, height = rect.height - 6f;
			string title = def.LabelCap;
			if (UirAssign.IconButton(new Rect(rect.x + 1f, y, 28f, height), "copy", !over ? null : from == pawn
					? "TD.CancelCopyStockUp".Translate(pawn.LabelShort) : "Copy Stock Up settings", title, on: from == pawn))
				copy(from == pawn ? null : pawn);
			bool canPaste = from != null && from != pawn;
			if (UirAssign.IconButton(new Rect(rect.x + 31f, y, 28f, height), "clipboard-text", !over ? null : canPaste
					? "TD.CopyStockUpFrom".Translate(from.LabelShort) : "Nothing copied", title, canPaste))
				paste(pawn);
			if (UirAssign.IconButton(new Rect(rect.xMax - 29f, y, 28f, height), "backpack", over ? "TD.StockUpSettingsForPawn".Translate(pawn.LabelShort) : null, title))
				Find.WindowStack.Add(opened = (Window)dialog.Invoke([pawn]));
		}

		public override int GetMinWidth(PawnTable table) => 96;
		public override int GetOptimalWidth(PawnTable table) => 96;
	}

	// ---- UI Rethemed - Assign (personal tweak): apparel policy column as wide as its names ---------------------
	// UIR gives the four policy columns (apparel, food, drug, reading) one shared width, 110 px each when the
	// table is tight; its dropdown then has about 56 px for the name, and "spacer ranged" / "spacer melee" both
	// read "spacer...". After UIR's layout the apparel column takes what its longest policy name needs (plus the
	// forced-apparel lock), up to UIR's own 300 px cap, from the other policy columns, which never go under UIR's
	// 110 px floor. Columns to the right move with it. The table's total width does not change.
	static class AssignApparelColumnWider
	{
		static FieldInfo shown;
		static AccessTools.FieldRef<object, PawnColumnDef> def;
		static AccessTools.FieldRef<object, object> policy;
		static AccessTools.FieldRef<object, float> x, width;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("UIRethemed.Assign.AssignColumns:Layout", optional: true) is not { } layout) return;
			var column = AccessTools.TypeByName("UIRethemed.Assign.AssignColumn");
			shown = AccessTools.Field(layout.DeclaringType, "shown");
			FieldInfo defField = AccessTools.Field(column, "def"), policyField = AccessTools.Field(column, "policy"),
				xField = AccessTools.Field(column, "x"), widthField = AccessTools.Field(column, "width");
			if (shown == null || defField == null || policyField == null || xField?.FieldType != typeof(float) || widthField?.FieldType != typeof(float))
			{
				Log.Error("[Harmony3StrictCompat] UIR Assign: AssignColumn no longer has the fields the wider apparel column needs; left as it is");
				return;
			}
			def = AccessTools.FieldRefAccess<object, PawnColumnDef>(defField);
			policy = AccessTools.FieldRefAccess<object, object>(policyField);
			x = AccessTools.FieldRefAccess<object, float>(xField);
			width = AccessTools.FieldRefAccess<object, float>(widthField);
			harmony.Patch(layout, postfix: new HarmonyMethod(typeof(AssignApparelColumnWider), nameof(Widen)));
		}

		static void Widen()
		{
			var columns = (IList)shown.GetValue(null);
			object apparel = null;
			int policies = 0;
			float total = 0f;
			foreach (var column in columns)
			{
				if (policy(column) == null || width(column) <= 0f) continue;
				policies++;
				total += width(column);
				if (def(column).defName == "Outfit") apparel = column;
			}
			if (apparel == null || policies < 2 || Current.Game == null) return;
			var font = Text.Font;
			Text.Font = GameFont.Small;
			float name = 0f;
			foreach (var outfit in Current.Game.outfitDatabase.AllOutfits)
				name = Mathf.Max(name, Text.CalcSize(outfit.label).x);
			Text.Font = font;
			// UIR's dropdown: 30 px icon and padding left of the name, 24 px arrow right of it; 26 px forced-apparel lock.
			float want = Mathf.Min(300f, Mathf.Ceil(name) + 2f + 30f + 24f + 26f, total - (policies - 1) * 110f);
			if (want <= width(apparel)) return;
			float other = Mathf.Floor((total - want) / (policies - 1));
			float shift = 0f;
			foreach (var column in columns)
			{
				if (width(column) <= 0f) continue;
				x(column) += shift;
				if (policy(column) == null) continue;
				float now = column == apparel ? want : other;
				shift += now - width(column);
				width(column) = now;
			}
		}
	}

	// ---- Compositable Loadouts x UI Rethemed - Assign: loadout column in the themed Assign table --------------
	// UIR's Assign table calls the column worker's DoHeader and DoCell for other mods' columns. Since 2026-12-07 it
	// restyles vanilla text buttons, image buttons and bars drawn there, but Compositable Loadouts' "current loadout"
	// column still has its per-pawn state dropdown, and its 65 px header makes the whole heading strip taller than
	// the "Manage" row. These prefixes skip CL's drawing and never call base.DoHeader, so UIR adds no heading of its
	// own (it does only when base.DoHeader runs). The user does not use loadout
	// states (2026-12-07). While UIR's Assign tab is on:
	//  - heading: CL's "Edit Loadout States" as a green UIR button "States" on the "Manage" row, "Loadout" under it;
	//  - cell: no per-pawn state dropdown; copy, paste (greyed until something is copied) and edit (pencil) as UIR
	//    icon buttons, side by side. Copy and
	//    paste keep CL's own input code (LoadoutCopyPaste.Draw); only its two texture draws are swapped;
	//  - header height 52 (UIR's own), width 96: three icon buttons.
	// With UIR's Assign tab off, and in CL's own Loadout Overview tab, everything draws as CL made it.
	static class LoadoutColumnThemed
	{
		static Func<Pawn, bool> holder;
		static Func<Pawn, string> editTip;
		static Func<string> statesLabel, statesTip;
		static Func<float, float> copyPasteWidth;
		static Action<Rect, Pawn> copyPaste;
		static MethodInfo states;
		static ConstructorInfo stateEditor, loadoutEditor;
		static bool inCell;

		internal static void Init(Harmony harmony)
		{
			var header = Harmony3StrictCompatMod.Target("Inventory.PawnColumnWorker_LoadoutState:DoHeader", optional: true);
			if (header == null || !UirAssign.Ready) return;
			var cell = Harmony3StrictCompatMod.Target("Inventory.PawnColumnWorker_LoadoutState:DoCell");
			var minWidth = Harmony3StrictCompatMod.Target("Inventory.PawnColumnWorker_LoadoutState:GetMinWidth");
			var optimalWidth = Harmony3StrictCompatMod.Target("Inventory.PawnColumnWorker_LoadoutState:GetOptimalWidth");
			var headerHeight = Harmony3StrictCompatMod.Target("Inventory.PawnColumnWorker_LoadoutState:GetMinHeaderHeight");
			var draw = Harmony3StrictCompatMod.Target("Inventory.LoadoutCopyPaste:Draw");
			var strings = AccessTools.TypeByName("Inventory.Strings");
			var stateType = AccessTools.TypeByName("Inventory.LoadoutState");
			MethodInfo[] api =
			[
				AccessTools.Method("Inventory.Utility:IsValidLoadoutHolder"),
				AccessTools.Method("Inventory.Strings:EditLoadoutDesc"),
				AccessTools.PropertyGetter(strings, "ModifyStates"),
				AccessTools.PropertyGetter(strings, "StatesExplanation"),
				AccessTools.Method("Inventory.LoadoutCopyPaste:Width"),
			];
			states = AccessTools.PropertyGetter(AccessTools.TypeByName("Inventory.LoadoutManager"), "States");
			stateEditor = stateType == null ? null : AccessTools.Constructor(AccessTools.TypeByName("Inventory.Dialog_LoadoutStateEditor"), [typeof(List<>).MakeGenericType(stateType)]);
			loadoutEditor = AccessTools.Constructor(AccessTools.TypeByName("Inventory.Dialog_LoadoutEditor"), [typeof(Pawn)]);
			if (cell == null || minWidth == null || optimalWidth == null || headerHeight == null || draw == null
				|| Array.IndexOf(api, null) >= 0 || states == null || stateEditor == null || loadoutEditor == null)
			{
				Log.Error("[Harmony3StrictCompat] Compositable Loadouts x UIR Assign: a method this fix calls no longer exists; the loadout column is left as it is");
				return;
			}
			holder = (Func<Pawn, bool>)api[0].CreateDelegate(typeof(Func<Pawn, bool>));
			editTip = (Func<Pawn, string>)api[1].CreateDelegate(typeof(Func<Pawn, string>));
			statesLabel = (Func<string>)api[2].CreateDelegate(typeof(Func<string>));
			statesTip = (Func<string>)api[3].CreateDelegate(typeof(Func<string>));
			copyPasteWidth = (Func<float, float>)api[4].CreateDelegate(typeof(Func<float, float>));
			copyPaste = (Action<Rect, Pawn>)draw.CreateDelegate(typeof(Action<Rect, Pawn>));
			var self = typeof(LoadoutColumnThemed);
			harmony.Patch(header, prefix: new HarmonyMethod(self, nameof(Header)));
			harmony.Patch(cell, prefix: new HarmonyMethod(self, nameof(Cell)));
			harmony.Patch(minWidth, postfix: new HarmonyMethod(self, nameof(MinWidth)));
			harmony.Patch(optimalWidth, postfix: new HarmonyMethod(self, nameof(OptimalWidth)));
			harmony.Patch(headerHeight, postfix: new HarmonyMethod(self, nameof(HeaderHeight)));
			harmony.Patch(draw, transpiler: new HarmonyMethod(self, nameof(SwapIcons)));
		}

		// Same two rows as UIR's policy columns: button 24 px, 4 px gap, label 24 px, from the bottom up.
		static bool Header(Rect rect)
		{
			if (!UirAssign.On()) return true;
			var label = new Rect(rect.x, rect.yMax - 24f, rect.width, 24f);
			UirAssign.Line(label, "Loadout", UirAssign.Dim(), GameFont.Small, TextAnchor.MiddleCenter);
			if (UirAssign.Button(new Rect(rect.x, label.y - 28f, rect.width, 24f), "States", UirAssign.Icon("sliders"), UirAssign.Green(), true, statesTip(), GameFont.Small, statesLabel(), false, false))
				Find.WindowStack.Add((Window)stateEditor.Invoke([states.Invoke(null, null)]));
			return false;
		}

		static bool Cell(Rect rect, Pawn pawn)
		{
			if (!UirAssign.On()) return true;
			if (!holder(pawn)) return false;
			inCell = true;
			float icons = copyPasteWidth(30f);
			try { copyPaste(new Rect(rect.x, rect.y + 3f, icons, rect.height - 6f), pawn); }
			finally { inCell = false; }
			if (icons < 60f)   // nothing copied: CL draws no paste icon; a greyed one fills its place, as in the Stock Up column
				UirAssign.IconButton(new Rect(rect.x + 31f, rect.y + 3f, 28f, rect.height - 6f), "clipboard-text", null, null, enabled: false);
			if (UirAssign.IconButton(new Rect(rect.xMax - 29f, rect.y + 3f, 28f, rect.height - 6f), "pencil", Mouse.IsOver(rect) ? editTip(pawn) : null, "AssignTabEdit".Translate()))
				Find.WindowStack.Add((Window)loadoutEditor.Invoke([pawn]));
			return false;
		}

		static void MinWidth(ref int __result) { if (UirAssign.On()) __result = 96; }
		static void OptimalWidth(ref int __result) { if (UirAssign.On()) __result = 96; }
		static void HeaderHeight(ref int __result) { if (UirAssign.On()) __result = 52; }

		static IEnumerable<CodeInstruction> SwapIcons(IEnumerable<CodeInstruction> instructions) =>
			Transpilers.MethodReplacer(instructions,
				AccessTools.Method(typeof(Widgets), nameof(Widgets.DrawTextureFitted), [typeof(Rect), typeof(Texture), typeof(float), typeof(float)]),
				AccessTools.Method(typeof(LoadoutColumnThemed), nameof(CopyPasteIcon)));

		// Stands in for CL's Widgets.DrawTextureFitted(rect, TexButton.Copy / Paste). CL greys the paste icon out
		// through GUI.color when the copied tags do not fit the pawn; the click itself stays in CL's code.
		static void CopyPasteIcon(Rect rect, Texture tex, float scale, float alpha)
		{
			if (!inCell)
			{
				Widgets.DrawTextureFitted(rect, tex, scale, alpha);
				return;
			}
			bool paste = tex == TexButton.Paste;
			bool enabled = !paste || GUI.color != Color.gray;
			GUI.color = Color.white;
			UirAssign.IconButton(new Rect(rect.x + 1f, rect.y, rect.width - 2f, rect.height), paste ? "clipboard-text" : "copy", null, null, enabled);
		}
	}

	// ---- Loadout Compositing x Better Workbench Management: "Count when away" on per-tag bills ----------------
	// Loadout Compositing shows BWM's "Count when away" checkbox on its "X per Tag" bills, but the two sides of such
	// a bill do not match with it on. The target (LoadoutManager.PawnsFor) counts tagged pawns spawned on the
	// bench's map; BWM's count then adds the gear of every player pawn that left that map and now sits in a
	// building, a caravan or a transporter. Each such pawn's gear is counted while the pawn is not, so the bill
	// looks one item ahead and a new tagged pawn gets nothing made. Seen 2026-12-01: a recruit got no drop suit,
	// the bill said 8/8 with one tagged colonist in a biosculpter pod. With the option off both sides count the
	// bench's map only and move together when pawns leave or return.
	// For per-tag bills: the checkbox is drawn greyed out with a tooltip and cannot be ticked, and a flag that is
	// already set (older bills, pasted or linked bill settings) is cleared when BWM counts the bill. Other bills
	// are untouched. The PawnsFor filter is fingerprinted: if Loadout Compositing starts counting pawns away in the
	// target, this fix has to go.
	static class CountAwayNotForPerTag
	{
		const string Tip = "Not used for \"X per Tag\" bills: their target only counts tagged pawns on this map, so also counting the gear of pawns away would leave new pawns without theirs.";

		static AccessTools.FieldRef<object, bool> countAway;
		static bool perTagDialog;

		internal static void Init(Harmony harmony, MethodInfo drawFilters)
		{
			Harmony3StrictCompatMod.Target("Inventory.LoadoutManager+<>c__DisplayClass26_0:<PawnsFor>b__0"); // fingerprint only: the "on the bill's map" filter
			if (Harmony3StrictCompatMod.Target("ImprovedWorkbenches.RecipeWorkerCounter_CountProducts_Detour:CountProducts") is not { } count) return;
			var flag = AccessTools.Field(AccessTools.TypeByName("ImprovedWorkbenches.ExtendedBillData"), "CountAway");
			if (flag?.FieldType != typeof(bool))
			{
				Log.Error("[Harmony3StrictCompat] BWM ExtendedBillData.CountAway is gone: BWM updated, redo the per-tag count-away fix");
				return;
			}
			countAway = AccessTools.FieldRefAccess<object, bool>(flag);
			harmony.Patch(count, prefix: new HarmonyMethod(typeof(CountAwayNotForPerTag), nameof(ClearFlag)));
			harmony.Patch(drawFilters, prefix: new HarmonyMethod(typeof(CountAwayNotForPerTag), nameof(NoteBill)),
				transpiler: new HarmonyMethod(typeof(CountAwayNotForPerTag), nameof(GreyCheckbox)));
		}

		// By position: CountProducts(extendedBillData, productThingDef, bill, ...).
		static void ClearFlag(object __0, Bill_Production __2)
		{
			if (__0 != null && countAway(__0) && BillCountCache.IsPerTag(__2)) countAway(__0) = false;
		}

		// By position: DrawFilters' first parameter is itself named __instance.
		static void NoteBill(Dialog_BillConfig __0) =>
			perTagDialog = __0 != null && Harmony3StrictCompatMod.BillOf(__0) is { } bill && BillCountCache.IsPerTag(bill);

		static IEnumerable<CodeInstruction> GreyCheckbox(IEnumerable<CodeInstruction> instructions)
		{
			var list = instructions.ToList();
			var checkbox = AccessTools.Method(typeof(Listing_Standard), nameof(Listing_Standard.CheckboxLabeled),
				[typeof(string), typeof(bool).MakeByRefType(), typeof(string), typeof(float), typeof(float)]);
			int desc = list.FindIndex(c => c.opcode == OpCodes.Ldstr && c.operand is "IW.CountAwayDesc");
			int call = desc < 0 || checkbox == null ? -1 : list.FindIndex(desc, c => c.Calls(checkbox));
			if (call < 0)
			{
				Log.Error("[Harmony3StrictCompat] BWM DrawFilters: \"Count when away\" checkbox not found, it stays tickable on per-tag bills (a set flag is still cleared)");
				return list;
			}
			list[call].opcode = OpCodes.Call;
			list[call].operand = AccessTools.Method(typeof(CountAwayNotForPerTag), nameof(Checkbox));
			return list;
		}

		// Same stack shape as Listing_Standard.CheckboxLabeled(label, ref checkOn, tooltip, height, labelPct).
		static void Checkbox(Listing_Standard listing, string label, ref bool checkOn, string tooltip, float height, float labelPct)
		{
			if (!perTagDialog)
			{
				listing.CheckboxLabeled(label, ref checkOn, tooltip, height, labelPct);
				return;
			}
			checkOn = false;
			// Listing_Standard.CheckboxLabeled's own layout, with the widget's disabled form.
			Rect rect = listing.GetRect(height != 0f ? height : Text.CalcHeight(label, listing.ColumnWidth * labelPct), labelPct);
			rect.width = Math.Min(rect.width + 24f, listing.ColumnWidth);
			TooltipHandler.TipRegion(rect, Tip);
			bool off = false;
			var color = GUI.color;
			GUI.color = new Color(1f, 1f, 1f, 0.4f);
			Widgets.CheckboxLabeled(rect, label, ref off, disabled: true);
			GUI.color = color;
			listing.Gap(listing.verticalSpacing);
		}
	}

	// Fortified Features Framework: its Pawn.GetGizmos postfix gives every player mech a "Mech modification"
	// button once Microelectronics is researched. The window only lists items that carry
	// CompProperties_AddHediffOnTarget (ModificationProfileDatabase), and only The Dead Man's Switch mods define
	// any; without them the window opens with no body slots and nothing to install. CanOpenFor now answers false
	// (no button) while there are no such items and no other mod registered its own window; with them it runs
	// unchanged. Both lists are filled at startup, so the answer is worked out once, on the first call in play.
	static class FffMechModificationNeedsItems
	{
		static PropertyInfo defsProp;
		static FieldInfo factoriesField;
		static bool? hide;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("Fortified.MechModificationWindowUtility:CanOpenFor") is not { } canOpen) return;
			// FieldInfo/PropertyInfo only: reading them here would run the classes' static constructors on the
			// loading thread, before the defs exist.
			defsProp = AccessTools.Property(AccessTools.TypeByName("Fortified.ModificationProfileDatabase"), "ModificationDefs");
			factoriesField = AccessTools.Field(canOpen.DeclaringType, "WindowFactories");
			if (defsProp == null || factoriesField == null)
			{
				Log.Error("[Harmony3StrictCompat] Fortified ModificationProfileDatabase.ModificationDefs or MechModificationWindowUtility.WindowFactories is gone: its mod updated, remove or redo this fix");
				return;
			}
			harmony.Patch(canOpen, prefix: new HarmonyMethod(typeof(FffMechModificationNeedsItems), nameof(OnlyWithItems)));
		}

		static bool OnlyWithItems(ref bool __result)
		{
			hide ??= !((IEnumerable<ThingDef>)defsProp.GetValue(null)).Any() && ((ICollection)factoriesField.GetValue(null)).Count == 0;
			if (hide != true) return true;
			__result = false;
			return false;
		}
	}

	// ---- UI Rethemed - Core: single-line text cut at its edge ------------------------------------------------
	// UIR sizes a single-line text rect to the text's Text.CalcSize width plus 1-2 px (StatsPage.DrawValue,
	// CoreWidgets.Width) and draws it with CoreWidgets.Line, then Theme.Label and GUI.Label, which clip to the rect.
	// The drawn glyphs reach 1-2 px past that measured width, so a right-aligned value loses a pixel column of its
	// first letter: info card "_egendary" (Quality Colors' coloured Quality label) and "Quick reload, oversized"
	// with a cut "Q" (plain text, Traits row), 2026-12-01. Measuring is not the gap: the stripped and Unity
	// rich-text CalcSize both gave 68 px for "Legendary". With word wrap off, Theme.Label gets 4 px more draw room
	// on the side the text grows into (left for right-aligned text, both sides for centred text). Layout,
	// truncation and the text position are unchanged; word-wrapped labels are untouched.
	static class UirLabelDrawRoom
	{
		const float Room = 4f;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("UIRethemed.Core.Theme:Label", args: [typeof(Rect), typeof(string), typeof(TextAnchor), typeof(Color), typeof(GameFont)]) is { } label)
				harmony.Patch(label, prefix: new HarmonyMethod(typeof(UirLabelDrawRoom), nameof(Widen)));
		}

		static void Widen(ref Rect rect, TextAnchor anchor)
		{
			if (Text.WordWrap) return;
			switch ((int)anchor % 3)
			{
				case 0: rect.xMax += Room; break;
				case 2: rect.xMin -= Room; break;
				default: rect.xMin -= Room / 2f; rect.xMax += Room / 2f; break;
			}
		}
	}

	// MutatorWorldIcons: WorldDrawLayer_MutatorWorldIcons.InitializeTileMaterialCache (run from Regenerate) logs "Tile N has multiple mutators: ..." with
	// Log.Message for every world tile that has more than one mutator icon, a leftover debug line (318 lines, each with a
	// stack trace, whenever the world layer is built on load). The mod has no setting for it. Transpiler: that one
	// Log.Message call becomes a pop of its string; the icons are built as before.
	static class MutatorIconsQuietLog
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("MutatorWorldIcons.WorldDrawLayer_MutatorWorldIcons:InitializeTileMaterialCache") is not { } regen) return;
			harmony.Patch(regen, transpiler: new HarmonyMethod(typeof(MutatorIconsQuietLog), nameof(NoTileLog)));
		}

		static IEnumerable<CodeInstruction> NoTileLog(IEnumerable<CodeInstruction> instructions)
		{
			var message = AccessTools.Method(typeof(Log), nameof(Log.Message), [typeof(string)]);
			int removed = 0;
			foreach (var ins in instructions)
			{
				if (ins.Calls(message))
				{
					removed++;
					yield return new CodeInstruction(OpCodes.Pop).WithLabels(ins.labels).WithBlocks(ins.blocks);
				}
				else yield return ins;
			}
			if (removed != 1)
				Log.Error($"[Harmony3StrictCompat] MutatorWorldIcons tile log: expected 1 Log.Message call, found {removed}");
		}
	}

	// Alpha Prefabs: the catalogue's "Export" button (prefab layout to a Blueprints blueprint, which can be rotated and
	// flipped) only shows when a mod whose packageId starts with "defi.blueprints" is active. Blueprints (Continued),
	// rimhunter.blueprints, has the same Blueprint / BuildableInfo constructors and BlueprintController.Add that the
	// export reaches by reflection, so the check also passes for it.
	static class AlphaPrefabsExportToBlueprintsContinued
	{
		internal static void Init(Harmony harmony)
		{
			if (!ModsConfig.IsActive("rimhunter.blueprints")) return;
			if (Harmony3StrictCompatMod.Target("AlphaPrefabs.BlueprintUtils:get_ModActive") is not { } active) return;
			harmony.Patch(active, postfix: new HarmonyMethod(typeof(AlphaPrefabsExportToBlueprintsContinued), nameof(Active)));
		}

		static void Active(ref bool __result) => __result = true;
	}

	// Hospitality: Vending machines: its own JobDriver_BuyItem.BuyThing (a copy of Hospitality's) always sends "A member
	// of X has bought Y for N silver." Hospitality's copy sends it only with its "Enable buy notification" setting on, so
	// with that setting off the messages still came, only for vending machine purchases (seen 2026-12-11 with yayo).
	// Transpiler: that one Messages.Message call goes through Send, which drops it while Hospitality's setting is off.
	static class VendingBuyMessageSetting
	{
		static System.Reflection.FieldInfo enabled;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("VendingMachines.JobDriver_BuyItem:BuyThing") is not { } buy) return;
			enabled = AccessTools.Field("Hospitality.ModSettings_Hospitality:enableBuyNotification");
			if (enabled == null) return;
			harmony.Patch(buy, transpiler: new HarmonyMethod(typeof(VendingBuyMessageSetting), nameof(GateMessage)));
		}

		static IEnumerable<CodeInstruction> GateMessage(IEnumerable<CodeInstruction> instructions)
		{
			var message = AccessTools.Method(typeof(Messages), nameof(Messages.Message), [typeof(string), typeof(LookTargets), typeof(MessageTypeDef), typeof(bool)]);
			var send = AccessTools.Method(typeof(VendingBuyMessageSetting), nameof(Send));
			int replaced = 0;
			foreach (var ins in instructions)
			{
				if (ins.Calls(message))
				{
					replaced++;
					ins.operand = send;
				}
				yield return ins;
			}
			if (replaced != 1)
				Log.Error($"[Harmony3StrictCompat] Vending machine purchase message: expected 1 Messages.Message call, found {replaced}");
		}

		static void Send(string text, LookTargets lookTargets, MessageTypeDef def, bool historical)
		{
			if ((bool)enabled.GetValue(null)) Messages.Message(text, lookTargets, def, historical);
		}
	}

	// Gravship Crew Manifest Saver: its PostOpen postfix on the gravship launch dialog clears the default assignments
	// and puts the saved pilot, copilot and crew back with RitualRoleAssignments.TryAssign, which never checks the
	// dialog's candidate pool. Vanilla's gravship filter (Precept_GravshipLaunch.GetRitualBeginWindow) leaves every
	// pawn in a lord out of that pool, so saved crew at a party end up assigned anyway. The widget sizes each box from
	// the pool's count: with 1 candidate the Crew box is one portrait wide, 4 crew stack down over "Not participating"
	// and the drag hint (seen 2026-12-02, binge party on a gravjumper site). Postfix on that postfix: every participant
	// outside the pool is unassigned again, as vanilla would never have offered it. A required pilot left empty is
	// then picked by hand, as for any saved pawn the mod finds unavailable.
	static class CrewManifestCandidatesOnly
	{
		static AccessTools.FieldRef<Dialog_BeginRitual, RitualRoleAssignments> assignments;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("GravshipCrewManifestSaver.Patch_Dialog_BeginGravshipLaunch_Constructor:Postfix") is not { } fill) return;
			assignments = AccessTools.FieldRefAccess<Dialog_BeginRitual, RitualRoleAssignments>("assignments");
			harmony.Patch(fill, postfix: new HarmonyMethod(typeof(CrewManifestCandidatesOnly), nameof(DropNonCandidates)));
		}

		static void DropNonCandidates(Dialog_BeginRitual __0)
		{
			if (__0 is not Dialog_BeginGravshipLaunch || assignments(__0) is not { } a) return;
			// Not a.Participants: it only walks the pool, so it never lists these pawns.
			var assigned = a.AllRolesForReading.SelectMany(r => a.AssignedPawns(r)).Concat(a.SpectatorsForReading).ToList();
			foreach (var p in assigned)
			{
				if (a.AllCandidatePawns.Contains(p)) continue;
				a.TryUnassignAnyRole(p); // may move it to the spectators
				a.SpectatorsForReading.Remove(p); // not RemoveParticipant: that adds it to the pool
			}
		}
	}

	// Gravship Crew Manifest Saver keeps one manifest per world (WorldComponent_CrewManifest). With two gravships
	// (Gravship Fleet) each launch window offers the crew of whichever ship launched last, and when none of those
	// pawns is on the launching ship's map the mod still clears vanilla's default picks, so the window opens empty.
	// This component keeps a copy of the manifest per grav engine (key: the engine's thingIDNumber). After a launch
	// the mod's manifest is copied to the engine's entry (postfix on vanilla TryExecuteOn, Priority.Last = after the
	// mod's own postfix there). Before the mod fills a launch window (prefix on its PostOpen postfix) the engine's
	// entry is copied back into the mod's component. The mod's fill is skipped, which leaves vanilla's defaults,
	// when another ship has an entry and this ship has none, or when no saved pawn is a colonist or slave on the
	// ship's map. A save from before this fix has no entries: the mod's single manifest serves until the first launch.
	// Entries of destroyed engines are never removed (a few pawn references each).
	public class CrewManifestPerShip : GameComponent
	{
		class Manifest : IExposable
		{
			public Pawn pilot, copilot, researcher, engineer;
			public List<Pawn> crew = new();
			public bool visitors = true, animals = true, mechs = true;

			public void ExposeData()
			{
				Scribe_References.Look(ref pilot, "pilot");
				Scribe_References.Look(ref copilot, "copilot");
				Scribe_References.Look(ref researcher, "researcher");
				Scribe_References.Look(ref engineer, "engineer");
				Scribe_Collections.Look(ref crew, "crew", LookMode.Reference);
				Scribe_Values.Look(ref visitors, "visitors", true);
				Scribe_Values.Look(ref animals, "animals", true);
				Scribe_Values.Look(ref mechs, "mechs", true);
				if (Scribe.mode != LoadSaveMode.PostLoadInit) return;
				crew ??= new();
				crew.RemoveAll(p => p == null);
			}

			public IEnumerable<Pawn> Pawns => crew.Append(pilot).Append(copilot).Append(researcher).Append(engineer).Where(p => p != null);
		}

		Dictionary<int, Manifest> ships = new();

		public CrewManifestPerShip(Game game) { }

		public override void ExposeData()
		{
			Scribe_Collections.Look(ref ships, "ships", LookMode.Value, LookMode.Deep);
			if (Scribe.mode == LoadSaveMode.PostLoadInit) ships ??= new();
		}

		static Type componentType;
		// lastPilot, lastCopilot, lastGravtechResearcher, lastGravtechEngineer, lastCrew, then the three checkboxes
		static FieldInfo[] fields;
		static AccessTools.FieldRef<Dialog_BeginRitual, TargetInfo> dialogTarget;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("GravshipCrewManifestSaver.Patch_Dialog_BeginGravshipLaunch_Constructor:Postfix") is not { } fill
				|| Harmony3StrictCompatMod.Target("GravshipCrewManifestSaver.Patch_RitualBehaviorWorker_GravshipLaunch_TryExecuteOn:Postfix") == null // fingerprint only: saves the manifest
				|| Harmony3StrictCompatMod.Target("RimWorld.RitualBehaviorWorker_GravshipLaunch:TryExecuteOn") is not { } execute) return;
			componentType = AccessTools.TypeByName("GravshipCrewManifestSaver.WorldComponent_CrewManifest");
			fields = new[] { "lastPilot", "lastCopilot", "lastGravtechResearcher", "lastGravtechEngineer", "lastCrew", "forceVisitorsToLeave", "boardColonyAnimals", "boardColonyMechs" }
				.Select(n => componentType == null ? null : AccessTools.Field(componentType, n)).ToArray();
			if (fields.Any(f => f == null)) { Log.Error("[Harmony3StrictCompat] Crew manifest per ship: WorldComponent_CrewManifest fields not found"); return; }
			dialogTarget = AccessTools.FieldRefAccess<Dialog_BeginRitual, TargetInfo>("target");
			harmony.Patch(fill, prefix: new HarmonyMethod(typeof(CrewManifestPerShip), nameof(LoadShip)));
			harmony.Patch(execute, postfix: new HarmonyMethod(typeof(CrewManifestPerShip), nameof(SaveShip)) { priority = Priority.Last });
		}

		static object Component => Find.World?.components.Find(c => c.GetType() == componentType);
		static Building_GravEngine Engine(TargetInfo console) => console.Thing?.TryGetComp<CompPilotConsole>()?.engine;

		static void SaveShip(TargetInfo target)
		{
			if (Current.Game?.GetComponent<CrewManifestPerShip>() is not { } store || Component is not { } c || Engine(target) is not { } engine) return;
			store.ships[engine.thingIDNumber] = new Manifest
			{
				pilot = (Pawn)fields[0].GetValue(c), copilot = (Pawn)fields[1].GetValue(c),
				researcher = (Pawn)fields[2].GetValue(c), engineer = (Pawn)fields[3].GetValue(c),
				crew = new List<Pawn>((List<Pawn>)fields[4].GetValue(c) ?? new()),
				visitors = (bool)fields[5].GetValue(c), animals = (bool)fields[6].GetValue(c), mechs = (bool)fields[7].GetValue(c),
			};
		}

		// False = the mod's fill does not run and vanilla's default assignments stay.
		static bool LoadShip(Dialog_BeginRitual __0)
		{
			if (__0 is not Dialog_BeginGravshipLaunch || Current.Game?.GetComponent<CrewManifestPerShip>() is not { } store
				|| Component is not { } c || Engine(dialogTarget(__0)) is not { } engine) return true;
			if (!store.ships.TryGetValue(engine.thingIDNumber, out var m)) return store.ships.Count == 0;
			var here = engine.Map?.mapPawns;
			if (here == null || !m.Pawns.Any(p => here.FreeColonistsSpawned.Contains(p) || here.SlavesOfColonySpawned.Contains(p))) return false;
			fields[0].SetValue(c, m.pilot); fields[1].SetValue(c, m.copilot);
			fields[2].SetValue(c, m.researcher); fields[3].SetValue(c, m.engineer);
			fields[4].SetValue(c, new List<Pawn>(m.crew));
			fields[5].SetValue(c, m.visitors); fields[6].SetValue(c, m.animals); fields[7].SetValue(c, m.mechs);
			return true;
		}
	}

	// Vanilla (Anomaly): the psychic ritual window opens with every colonist under "Not participating", so the same
	// invoker and chanters are dragged out of 20 portraits for every cast. Same idea as Gravship Crew Manifest Saver,
	// which only handles Dialog_BeginGravshipLaunch (another class tree). Prefix on Dialog_BeginPsychicRitual.Start
	// stores the pawns of each role, keyed by role def (Invoker, Chanter, ChanterAdvanced, Defender), so one choice
	// serves every ritual that uses the role. Postfix on the dialog constructor puts them back. The ritual's target
	// role is never stored: its rituals harm or change the target, so that pawn is picked by hand each time.
	// Guards: the dialog's candidate pool (the lesson of CrewManifestCandidatesOnly), vanilla's own role check inside
	// TryAssign (other lord such as a party, mental state, bleeding, no path, ideoligion, no psychic sensitivity), and
	// two that vanilla lets through in the dialog: any downed pawn and a deathresting one (vanilla would wake it).
	public class PsychicRitualLastCast : GameComponent
	{
		Dictionary<PsychicRitualRoleDef, List<Pawn>> last = new();
		List<PsychicRitualRoleDef> keys;
		List<List<Pawn>> values;

		public PsychicRitualLastCast(Game game) { }

		public override void ExposeData()
		{
			if (Scribe.mode == LoadSaveMode.Saving)
				foreach (var pawns in last.Values) pawns.RemoveAll(p => p?.Discarded ?? true);
			// Same call as PsychicRitualRoleAssignments.ExposeData uses for its role lists.
			Scribe_Collections.Look(ref last, "last", LookMode.Def, LookMode.Reference, ref keys, ref values, logNullErrors: false, saveDestroyedKeys: false, saveDestroyedValues: true);
			if (Scribe.mode != LoadSaveMode.PostLoadInit) return;
			last ??= new();
			last.RemoveAll(kv => kv.Key == null || kv.Value == null);
			foreach (var pawns in last.Values) pawns.RemoveAll(p => p == null);
		}

		internal static void Init(Harmony harmony)
		{
			// Game methods: read from the mod constructor, before anything patches them.
			var ctor = AccessTools.DeclaredConstructor(typeof(Dialog_BeginPsychicRitual), [typeof(PsychicRitualDef), typeof(PsychicRitualCandidatePool), typeof(PsychicRitualRoleAssignments), typeof(Map)]);
			Harmony3StrictCompatMod.Fingerprint("RimWorld.Dialog_BeginPsychicRitual:.ctor", ctor);
			if (ctor == null || Harmony3StrictCompatMod.Target("RimWorld.Dialog_BeginPsychicRitual:Start") is not { } start) return;
			harmony.Patch(ctor, postfix: new HarmonyMethod(typeof(PsychicRitualLastCast), nameof(PutBack)));
			harmony.Patch(start, prefix: new HarmonyMethod(typeof(PsychicRitualLastCast), nameof(Remember)));
		}

		static PsychicRitualRoleDef TargetRole(PsychicRitualDef def) => (def as PsychicRitualDef_InvocationCircle)?.TargetRole;

		static void Remember(PsychicRitualDef ___psychicRitualDef, PsychicRitualRoleAssignments ___assignments)
		{
			if (Current.Game?.GetComponent<PsychicRitualLastCast>() is not { } store) return;
			var target = TargetRole(___psychicRitualDef);
			foreach (var (role, pawns) in ___assignments.RoleAssignments)
				if (role != target) store.last[role] = new List<Pawn>(pawns);
		}

		static void PutBack(PsychicRitualDef __0, PsychicRitualCandidatePool __1, PsychicRitualRoleAssignments __2)
		{
			if (__1 == null || __2 == null || Current.Game?.GetComponent<PsychicRitualLastCast>() is not { } store) return;
			var target = TargetRole(__0);
			foreach (var role in __2.RoleAssignments.Keys.ToList())
			{
				if (role == target || !store.last.TryGetValue(role, out var pawns)) continue;
				foreach (var p in pawns)
					if (p != null && __1.AllCandidatePawns.Contains(p) && !p.Downed && !p.Deathresting && !__2.PawnParticipating(p))
						__2.TryAssign(p, role, out _);
			}
		}
	}

	// Vanilla Traits Expanded: its Snob postfix on JobDriver_ViewArt.WaitTickAction reads pawn.CurJob.targetA.Thing.
	// Vanilla's WaitTickAction, which runs first, may already have ended the job (JoyTickCheckEnd with EndJob), and the
	// next job's target A is then not the art: "StatRequest for null thing" followed by "Exception in JobDriver tick for
	// pawn Kale driver=JobDriver_ViewArt" (6 in one session, 2026-12-01). Prefix: the postfix runs only while the
	// driver's own job is still current and its target is a building.
	static class VteSnobArtEndedJob
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("VanillaTraitsExpanded.WaitTickAction_Patch:Postfix") is not { } snob) return;
			harmony.Patch(snob, prefix: new HarmonyMethod(typeof(VteSnobArtEndedJob), nameof(JobStillCurrent)));
		}

		static bool JobStillCurrent(JobDriver_ViewArt __0) =>
			__0?.pawn?.CurJob is { } job && job == __0.job && job.targetA.Thing is Building;
	}

	// Vanilla Expanded Framework: a heavy weapon (HeavyWeapon extension, e.g. VWE Frontier's handheld Gatling gun, which
	// needs an exoframe) is dropped at pawn.Position by a postfix on Pawn_ApparelTracker.Notify_ApparelRemoved as soon
	// as the apparel it needs comes off. PawnGenerator.RedressPawn destroys a world pawn's apparel one piece at a time
	// when it reuses the pawn for a raid group; the pawn is not spawned, Position is invalid, and each piece logs a red
	// "<pawn> tried to drop <weapon> at invalid cell" (5 for Shaath, 2026-12-01). The redress replaces the weapon
	// anyway. Prefix: the drop runs only for a spawned pawn, as vanilla only drops gear on the map.
	static class VefHeavyWeaponUnspawnedDrop
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("VEF.Weapons.VanillaExpandedFramework_Pawn_ApparelTracker_Notify_ApparelRemoved_Patch:Postfix") is not { } drop) return;
			harmony.Patch(drop, prefix: new HarmonyMethod(typeof(VefHeavyWeaponUnspawnedDrop), nameof(OnlySpawned)));
		}

		static bool OnlySpawned(Pawn_ApparelTracker __0) => __0?.pawn?.Spawned == true;
	}

	// Vanilla 1.7: Thing.DoTick ticks the contents of every thing that holds others (ThingOwner.DoTick), and
	// MinifiedThing (an uninstalled building's box) is such a holder. So a boxed building keeps ticking. Its comps
	// still remember the power and fuel it had when it was uninstalled, and CompHeatPusher pushes heat at PositionHeld
	// (the box's cell). Seen 2026-12-01: a storage room held at 32-36 C against a full-power AC by a boxed R.T.G.
	// (Fortification Industrial - Nuclear Dawn, 30 heat/s, no cap) and boxed portable chemfuel generators (VFE Power,
	// 6 heat/s); found with a temporary probe on RoomTempTracker.Temperature.
	// Prefix on ThingOwner.DoTick: a box's container does not tick its contents (no heat, no fuel burn, no other comp
	// work). A postfix on ThingOwnerUtility.ContentsSuspended did nothing in game: that 43-byte method is inlined
	// into Thing.DoTick.
	static class MinifiedContentsIdle
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("Verse.ThingOwner:DoTick") is not { } doTick) return;
			harmony.Patch(doTick, prefix: new HarmonyMethod(typeof(MinifiedContentsIdle), nameof(NotInBox)));
		}

		static bool NotInBox(ThingOwner __instance) => __instance.Owner is not MinifiedThing;
	}

	// Vanilla Skyfaller.SpawnThings places each thing it carries with GenPlace Near: within about 13 cells, under
	// GenSpawn.CanSpawnAt rules. Impact then destroys whatever is still inside. The shuttle landing check
	// (RoyalTitlePermitWorker_CallShuttle.ShuttleCanLandHere, run when the spot is picked and again on arrival)
	// does not test everything CanSpawnAt does, so a shuttle can pass both and still find no spot on impact. The
	// shuttle then vanishes with every passenger and all cargo, without any log line (2026-12-01: TTSS cargo
	// shuttle, two colonists lost on a gravship map). This postfix rescues a building or pawn that is still in the
	// skyfaller: it spawns it on the nearest spot (within 40 cells, then anywhere on the map) that passes CanSpawnAt and the
	// landing-check cell rules, ignoring the skyfaller itself, which is still spawned on the impact cells.
	// A shuttle spawned anywhere ends ShipJob_Arrive normally, and its unload job drops the passengers. With no
	// spot at all, it drops the building's transporter contents at the impact cell; only the building is lost. Every
	// rescue logs a warning naming the CanSpawnAt and landing-check result at the impact cell.
	static class SkyfallerKeepsUnplacedShuttle
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("RimWorld.Skyfaller:SpawnThings") is not { } spawnThings) return;
			harmony.Patch(spawnThings, postfix: new HarmonyMethod(typeof(SkyfallerKeepsUnplacedShuttle), nameof(Rescue)));
		}

		static void Rescue(Skyfaller __instance)
		{
			var inner = __instance.innerContainer;
			Map map = __instance.Map;
			if (map == null) return;
			IntVec3 at = __instance.Position;
			for (int i = inner.Count - 1; i >= 0; i--)
			{
				Thing thing = inner[i];
				if (thing is not Building && thing is not Pawn) continue;
				Rot4 rot = thing.Rotation;
				ThingDef def = thing.def;
				// The landing skyfaller is still spawned here, so ShuttleCanLandHere would refuse every cell under it
				// ("Blocked by"). Its per-cell rules are repeated with the skyfaller itself ignored.
				bool CellOk(IntVec3 c)
				{
					if (!c.InBounds(map) || c.Fogged(map) || !c.Walkable(map)) return false;
					RoofDef roof = c.GetRoof(map);
					if (roof != null && (roof.isNatural || roof.isThickRoof)) return false;
					foreach (Thing t in c.GetThingList(map))
						if (t != __instance && (t is IActiveTransporter || t is Skyfaller || (t.def.category == ThingCategory.Building && !t.def.building.isPowerConduit) || (t.def.plant?.IsTree ?? false)))
							return false;
					return true;
				}
				bool Fits(IntVec3 c)
				{
					if (!GenSpawn.CanSpawnAt(def, c, map, rot, canWipeEdifices: false)) return false;
					if (thing is Pawn) return true;
					foreach (IntVec3 o in GenAdj.OccupiedRect(c, rot, def.size)) if (!CellOk(o)) return false;
					return !def.hasInteractionCell || CellOk(ThingUtility.InteractionCellWhenAt(def, c, rot, map));
				}
				var bad = new List<string>();
				if (!def.CanSpawnAt(at, rot, map)) bad.Add("def.CanSpawnAt");
				if (!at.Walkable(map)) bad.Add("centre not walkable");
				if (at.GetThingList(map).Any(t => t != __instance && GenSpawn.SpawningWipes(def, t.def, ignoreDestroyable: true) && !t.def.destroyable)) bad.Add("indestructible thing at centre");
				if (def.category == ThingCategory.Building && !GenConstruct.CanBuildOnTerrain(def, at, map, rot)) bad.Add("terrain");
				if (def.HasSingleOrMultipleInteractionCells && !GenConstruct.InteractionCellStandable(def, at, rot, map)) bad.Add("interaction cell not standable");
				if (!GenConstruct.NotBlockingAnyInteractionCells(def, at, rot, map)) bad.Add("blocks another building's interaction cell");
				foreach (IntVec3 o in GenAdj.OccupiedRect(at, rot, def.size)) if (!o.InBounds(map)) { bad.Add("footprint out of bounds"); break; }
				string why = "CanSpawnAt fails on: " + (bad.Count == 0 ? "nothing at centre (failed on every cell within 13 cells)" : string.Join(", ", bad));
				IntVec3 cell = IntVec3.Invalid;
				int radial = GenRadial.NumCellsInRadius(40f);
				for (int k = 0; k < radial; k++)
				{
					IntVec3 c = at + GenRadial.RadialPattern[k];
					if (c.InBounds(map) && Fits(c)) { cell = c; break; }
				}
				if (cell.IsValid || CellFinder.TryFindRandomCell(map, Fits, out cell))
				{
					inner.Remove(thing);
					GenSpawn.Spawn(thing, cell, map, rot);
					Log.Warning($"[Harmony3StrictCompat] {__instance.def.defName} could not place {thing.LabelShort} near {at} ({why}); spawned it at {cell} instead of destroying it");
					Messages.Message($"{thing.LabelShortCap} could not land at the chosen spot and landed nearby instead.", thing, MessageTypeDefOf.NeutralEvent);
					continue;
				}
				int dropped = 0;
				if (thing.TryGetComp<CompTransporter>() is { } transporter)
				{
					dropped = transporter.innerContainer.Count;
					transporter.innerContainer.TryDropAll(at, map, ThingPlaceMode.Near);
				}
				Log.Warning($"[Harmony3StrictCompat] {__instance.def.defName} could not place {thing.LabelShort} anywhere on the map ({why}); dropped its {dropped} contained things at {at}, the {thing.LabelShort} itself is lost");
			}
		}
	}

	// Long-range mineral scanners (vanilla, Fortifications - Industrial's radio terminal): personal tweak, not a fix.
	// The mineral menu gets a first entry "Nothing (no scanning)". It turns scanning off: CanUseNow answers false with
	// a reason, so the scan work giver skips the building and a running scan job ends. The building keeps every other
	// use (the radio stays a comms console and a recreation spot). Picking a mineral turns scanning back on. The flag
	// is saved on the comp as h3sc_scanOff; a save loaded without this mod ignores it and scans again.
	static class MineralScannerOff
	{
		static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CompLongRangeMineralScanner, object> off = new();
		static FieldInfo targetField;
		static Texture2D offIcon;

		internal static void Init(Harmony harmony)
		{
			var canUse = Harmony3StrictCompatMod.Target("RimWorld.CompScanner:get_CanUseNow");
			var expose = Harmony3StrictCompatMod.Target("RimWorld.CompLongRangeMineralScanner:PostExposeData");
			var gizmos = Harmony3StrictCompatMod.Target("RimWorld.CompLongRangeMineralScanner:CompGetGizmosExtra");
			targetField = AccessTools.Field(typeof(CompLongRangeMineralScanner), "targetMineable");
			if (canUse == null || expose == null || gizmos == null || targetField == null)
			{
				Log.Error("[Harmony3StrictCompat] CompLongRangeMineralScanner changed: game updated, redo the scanner Nothing option");
				return;
			}
			harmony.Patch(canUse, postfix: new HarmonyMethod(typeof(MineralScannerOff), nameof(CanUseNow)));
			harmony.Patch(expose, postfix: new HarmonyMethod(typeof(MineralScannerOff), nameof(Expose)));
			harmony.Patch(gizmos, postfix: new HarmonyMethod(typeof(MineralScannerOff), nameof(Gizmos)));
		}

		static bool IsOff(CompLongRangeMineralScanner s) => off.TryGetValue(s, out _);

		static void Set(CompLongRangeMineralScanner s, bool value)
		{
			off.Remove(s);
			if (value) off.Add(s, null);
		}

		static void CanUseNow(CompScanner __instance, ref AcceptanceReport __result)
		{
			if (__result.Accepted && __instance is CompLongRangeMineralScanner s && IsOff(s)) __result = "scanning set to Nothing";
		}

		static void Expose(CompLongRangeMineralScanner __instance)
		{
			bool value = IsOff(__instance);
			Scribe_Values.Look(ref value, "h3sc_scanOff", false);
			if (Scribe.mode == LoadSaveMode.LoadingVars) Set(__instance, value);
		}

		static IEnumerable<Gizmo> Gizmos(IEnumerable<Gizmo> __result, CompLongRangeMineralScanner __instance)
		{
			string desc = "CommandSelectMineralToScanForDesc".Translate();
			foreach (var gizmo in __result)
			{
				if (gizmo is Command_Action command && command.defaultDesc == desc)
				{
					if (IsOff(__instance))
					{
						command.defaultLabel = "CommandSelectMineralToScanFor".Translate() + ": Nothing";
						command.icon = offIcon ??= ContentFinder<Texture2D>.Get("UI/Designators/Cancel");
						command.iconAngle = 0f;
						command.iconOffset = Vector2.zero;
					}
					command.action = OpenMenu;
				}
				yield return gizmo;
			}
		}

		// Vanilla's menu plus the Nothing entry. Like vanilla, a pick applies to every selected scanner.
		static void OpenMenu()
		{
			var list = new List<FloatMenuOption> { new("Nothing (no scanning)", () => ForSelected(s => Set(s, true))) };
			foreach (ThingDef def in ((GenStep_PreciousLump)GenStepDefOf.PreciousLump.genStep).mineables)
			{
				ThingDef local = def;
				list.Add(new FloatMenuOption(local.building.mineableThing.LabelCap, () => ForSelected(s => { targetField.SetValue(s, local); Set(s, false); }),
					MenuOptionPriority.Default, null, null, 29f, rect => Widgets.InfoCardButton(rect.x + 5f, rect.y + (rect.height - 24f) / 2f, local.building.mineableThing)));
			}
			Find.WindowStack.Add(new FloatMenu(list));
		}

		static void ForSelected(Action<CompLongRangeMineralScanner> act)
		{
			foreach (object o in Find.Selector.SelectedObjects)
				if (o is Thing t && t.TryGetComp<CompLongRangeMineralScanner>() is { } s) act(s);
		}
	}

	// ---- Vanilla: a meditating pawn's two fail checks run every 30 ticks instead of every tick ---------------------
	// JobDriver_Meditate's toil has two FailOn conditions the game asks on every tick of every meditating pawn:
	// b__16_1 recomputes the focus object's MeditationFocusStrength stat for the pawn (every stat part, Vanilla
	// Psycasts Expanded's included), b__16_2 is !CanMeditateNow (bleeding and medical rest checks over the pawn's
	// hediffs) || !SafeEnvironmentalConditions. DPA 2026-12-01 (7 meditating psycasters): 5.8 us and 12.4 us per
	// pawn per tick, 0.13 ms a tick, about 3% of the tick; with WOWGAG's meditation batching on they are the larger
	// part of what a meditating pawn costs.
	// Prefix on both: the original runs on the pawn's own 30-tick hash interval, other ticks answer "do not fail".
	// So a pawn that starts bleeding, gets too tired or loses its focus strength keeps meditating for at most 30
	// ticks (half a second of game time) longer. A despawned or forbidden focus still ends the job at once (those
	// are separate fail conditions), and so does being downed. A one-time line reports the share that ran.
	static class MeditationFailChecksRate
	{
		const int Interval = 30;
		static int asked, ran;
		static bool reported;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("RimWorld.JobDriver_Meditate:<MakeNewToils>b__16_1") is not MethodInfo focus
				|| Harmony3StrictCompatMod.Target("RimWorld.JobDriver_Meditate:<MakeNewToils>b__16_2") is not MethodInfo canMeditate) return;
			if (focus.ReturnType != typeof(bool) || canMeditate.ReturnType != typeof(bool) || focus.IsStatic || canMeditate.IsStatic)
			{
				Log.Error("[Harmony3StrictCompat] JobDriver_Meditate fail-check lambdas changed shape: the game updated, remove or redo this fix");
				return;
			}
			var due = new HarmonyMethod(typeof(MeditationFailChecksRate), nameof(Due));
			harmony.Patch(focus, prefix: due);
			harmony.Patch(canMeditate, prefix: due);
		}

		static bool Due(JobDriver_Meditate __instance, ref bool __result)
		{
			asked++;
			if (__instance.pawn.IsHashIntervalTick(Interval))
			{
				ran++;
				return true;
			}
			if (!reported && asked >= 6000)
			{
				reported = true;
				Log.Message($"[Harmony3StrictCompat] Meditation fail checks: {ran} of {asked} ran, the rest wait for the pawn's {Interval}-tick turn");
			}
			__result = false;
			return false;
		}
	}
	// Vanilla Quests Expanded - Ancients, personal tweak: the archogen injector's "Choose genes" window does not say whose
	// genes they are. The window holds no pawn, only the callback the injector builds; that lambda captures the pawn, so
	// the postfix finds it in the delegate's closure (one nested display class deep at most) and writes the pawn's short
	// name at the right of the title row.
	static class VqeaGeneChoicePawnName
	{
		static AccessTools.FieldRef<object, Delegate> callback;
		static Window window;
		static Pawn pawn;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("VanillaQuestsExpandedAncients.Window_GeneChoice:DoWindowContents") is not { } draw) return;
			callback = AccessTools.FieldRefAccess<object, Delegate>(AccessTools.Field(draw.DeclaringType, "onGenesSelected"));
			harmony.Patch(draw, postfix: new HarmonyMethod(typeof(VqeaGeneChoicePawnName), nameof(DrawPawnName)));
		}

		static void DrawPawnName(Window __instance, Rect __0)
		{
			if (__instance != window)
			{
				window = __instance;
				pawn = FindPawn(callback(__instance)?.Target, 2);
			}
			if (pawn == null) return;
			Text.Font = GameFont.Medium;
			Text.Anchor = TextAnchor.UpperRight;
			GUI.color = ColorLibrary.SkyBlue;
			Widgets.Label(new Rect(0f, 0f, __0.width, 40f), pawn.LabelShortCap.Truncate(__0.width / 2f));
			GUI.color = Color.white;
			Text.Anchor = TextAnchor.UpperLeft;
			Text.Font = GameFont.Small;
		}

		static Pawn FindPawn(object closure, int depth)
		{
			if (closure == null || depth == 0) return null;
			foreach (var f in closure.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
			{
				var v = f.GetValue(closure);
				if (v is Pawn p) return p;
				if (f.FieldType.Name.Contains("DisplayClass") && FindPawn(v, depth - 1) is { } inner) return inner;
			}
			return null;
		}
	}
	// Hospitality: colonists get "Slept on ground" when they leave a medical bed (after surgery, or once healed). The
	// LayDown toil's finish actions run in order: FailOnBedNoLongerUsable first kicks the pawn out of a bed that is no
	// longer usable (a medical bed once the pawn needs no medical rest), which clears the in-bed posture, then
	// FinalizeLayingJob calls ApplyBedThoughts(actor, bed). Vanilla uses the bed it is passed. Hospitality's prefix
	// replaces the whole method and asks actor.CurrentBed() instead, which is null after the kick. A first-priority
	// prefix on the game method keeps the passed bed, and a transpiler makes Hospitality's replacement use it.
	static class HospitalityBedThoughtsPassedBed
	{
		[ThreadStatic] static Building_Bed passedBed;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("Hospitality.Patches.Toils_LayDown_Patch+ApplyBedThoughts:Replacement") is not { } replacement) return;
			if (Harmony3StrictCompatMod.Target("RimWorld.Toils_LayDown:ApplyBedThoughts") is not { } apply) return;
			harmony.Patch(apply, prefix: new HarmonyMethod(typeof(HospitalityBedThoughtsPassedBed), nameof(KeepBed)) { priority = Priority.First });
			harmony.Patch(replacement, transpiler: new HarmonyMethod(typeof(HospitalityBedThoughtsPassedBed), nameof(UsePassedBed)));
		}

		static void KeepBed(Building_Bed __1) => passedBed = __1;

		static Building_Bed Bed(Pawn actor)
		{
			var bed = passedBed ?? actor.CurrentBed();
			passedBed = null;
			return bed;
		}

		static IEnumerable<CodeInstruction> UsePassedBed(IEnumerable<CodeInstruction> instructions)
		{
			var currentBed = AccessTools.Method(typeof(RestUtility), nameof(RestUtility.CurrentBed), new[] { typeof(Pawn) });
			int found = 0;
			foreach (var ins in instructions)
			{
				if (ins.Calls(currentBed))
				{
					found++;
					ins.opcode = OpCodes.Call;
					ins.operand = AccessTools.Method(typeof(HospitalityBedThoughtsPassedBed), nameof(Bed));
				}
				yield return ins;
			}
			if (found != 1) Log.Error($"[Harmony3StrictCompat] Hospitality bed thoughts: expected 1 CurrentBed call, found {found}");
		}
	}
	// Facial Animation: hediffs draw face pieces on the head of every humanlike: vanilla bionic and archotech eyes,
	// void-touched gray eyes, and Prothesis Texture's psylink "third eye", neurocalculator, mindscrew and the like. On a
	// race or xenotype turned off in Facial Animation's settings (Kosmians: a blank, faceless head) they float on an
	// empty head. A postfix on PawnRenderTree.ShouldAddNodeToTree, which runs only while the render tree is built,
	// drops every hediff render node whose parent tag is Head for pawns that Facial Animation's own
	// ShouldDrawRaceXenoType rejects. Same race/xenotype keys as the FA settings list, so ticking a race back on in FA
	// brings them back at the pawn's next render tree rebuild.
	static class FacelessHeadHediffNodes
	{
		static FieldInfo settingsField;
		static MethodInfo shouldDraw;
		static HashSet<PawnRenderNodeProperties> headHediffNodes;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("FacialAnimation.FacialAnimationModSettings:ShouldDrawRaceXenoType") is not { } should) return;
			// Only the FieldInfo here: FA's Settings is set in its own Mod constructor, which may not have run yet.
			if (Harmony3StrictCompatMod.FieldByName("FacialAnimation.FacialAnimationMod:Settings") is not { } field) return;
			if (Harmony3StrictCompatMod.Target("Verse.PawnRenderTree:ShouldAddNodeToTree") is not { } add) return;
			shouldDraw = should;
			settingsField = field;
			harmony.Patch(add, postfix: new HarmonyMethod(typeof(FacelessHeadHediffNodes), nameof(SkipOnFacelessHead)));
		}

		// Built on the first call: defs are loaded by the time any render tree is.
		static HashSet<PawnRenderNodeProperties> HeadHediffNodes()
		{
			if (headHediffNodes != null) return headHediffNodes;
			var set = new HashSet<PawnRenderNodeProperties>(); // filled before it is published: render trees may build off the main thread
			foreach (var def in DefDatabase<HediffDef>.AllDefsListForReading)
				if (def.HasDefinedGraphicProperties)
					foreach (var props in def.RenderNodeProperties)
						if (props.parentTagDef == PawnRenderNodeTagDefOf.Head) set.Add(props);
			return headHediffNodes = set;
		}

		static void SkipOnFacelessHead(PawnRenderTree __instance, PawnRenderNodeProperties props, ref bool __result)
		{
			if (!__result || !HeadHediffNodes().Contains(props)) return;
			if (settingsField.GetValue(null) is { } settings && !(bool)shouldDraw.Invoke(settings, new object[] { __instance.pawn }))
				__result = false;
		}
	}
	// Vanilla Quests Expanded - Ancients: the archogen injector's rejection chance depends on the order its lab equipment
	// linked. ApplyFacilityModifiers adds each linked facility's rejectionWeightOffset and floors the weight at 0 after
	// every one, so with 5 rejection buffer coils (-5 each) and 4 ENIACs (-10 each, Fortifications - Industrial) the
	// weight is already 0 when the mutagen inhibitor core's +25 comes, and the injection shows 27% rejection; with the
	// core earlier in the list the same lab shows 0% (seen 2026-12-03, 73% / 27% with every facility linked). The same
	// method feeds both the window's odds and the real roll (CalculateOutcome). Postfix: the rejection weight becomes
	// base + all offsets, floored once. Ideal patient (weight forced to 0 by the mod) is left alone.
	static class VqeaRejectionOrderFree
	{
		static FieldInfo outcomeType, baseWeight, rejectionOffset;
		static PropertyInfo occupant;
		static Type extensionType;
		static TraitDef idealPatient;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("VanillaQuestsExpandedAncients.Building_ArchogenInjector:ApplyFacilityModifiers") is not { } apply) return;
			var outcomeDef = AccessTools.TypeByName("VanillaQuestsExpandedAncients.ArchiteInjectionOutcomeDef");
			extensionType = AccessTools.TypeByName("VanillaQuestsExpandedAncients.ArchiteLabFacilityExtension");
			outcomeType = AccessTools.Field(outcomeDef, "outcomeType");
			baseWeight = AccessTools.Field(outcomeDef, "baseWeight");
			rejectionOffset = AccessTools.Field(extensionType, "rejectionWeightOffset");
			occupant = AccessTools.Property(apply.DeclaringType, "Occupant");
			harmony.Patch(apply, postfix: new HarmonyMethod(typeof(VqeaRejectionOrderFree), nameof(SumRejection)));
		}

		static void SumRejection(Building __instance, object __0)
		{
			if (__0 is not IDictionary weights) return;
			object rejection = null;
			foreach (var key in weights.Keys)
				if (outcomeType.GetValue(key).ToString() == "Rejection") { rejection = key; break; }
			if (rejection == null) return;
			idealPatient ??= DefDatabase<TraitDef>.GetNamedSilentFail("VQE_IdealPatient");
			if (occupant.GetValue(__instance) is Pawn p && idealPatient != null && p.story?.traits?.HasTrait(idealPatient) == true) return;
			int weight = (int)baseWeight.GetValue(rejection);
			if (__instance.GetComp<CompAffectedByFacilities>() is { } links)
				foreach (var facility in links.LinkedFacilitiesListForReading)
					if (facility.def.modExtensions?.FirstOrDefault(extensionType.IsInstanceOfType) is { } ext)
						weight += (int)rejectionOffset.GetValue(ext);
			weights[rejection] = Mathf.Max(0, weight);
		}
	}

	// Vanilla Quests Expanded - Ancients: the pawn inside the archogen injector is never drawn. The class is built on
	// the vanilla subcore scanner's pattern (same PawnDrawOffset formula, same sounds) but lacks the scanner's
	// DynamicDrawPhaseAt override that draws the occupant; the mod's own Ancient Wonderdoc has it. A comp added to the
	// def draws the pawn standing behind the pod's window (the mod's PawnDrawOffset of a third of a cell sideways does
	// not match its art, so it is not used). To put the pawn inside the pod, the pod's own texture is drawn again above
	// the pawn with the black window cut out: the png is read from the mod's folder, the window is flood-filled from a
	// known point and made transparent. If that fails the pawn is drawn in front of the pod. Seen from the back
	// (building facing north) the pod has no window and nothing is drawn. The pawn is drawn without the far-zoom pawn
	// atlas (disableCache), because with it the pawn vanished when zoomed out. If the mod gives the class its own draw
	// method, the comp is not added.
	[StaticConstructorOnStartup]
	static class VqeaInjectorPawn
	{
		static readonly MethodInfo preRender = AccessTools.Method(typeof(PawnRenderer), "ParallelGetPreRenderResults");
		static readonly FieldInfo preRenderResults = AccessTools.Field(typeof(PawnRenderer), "results");
		static readonly bool uncached;
		static readonly object[] preRenderArgs = new object[4];
		static readonly Material[] fronts = new Material[4];
		static readonly bool[] frontTried = new bool[4];

		static VqeaInjectorPawn()
		{
			var def = DefDatabase<ThingDef>.GetNamedSilentFail("VQEA_ArchogenInjector");
			if (def?.thingClass == null || !typeof(IThingHolder).IsAssignableFrom(def.thingClass)) return;
			if (AccessTools.DeclaredMethod(def.thingClass, "DynamicDrawPhaseAt") != null || AccessTools.DeclaredMethod(def.thingClass, "DrawAt") != null)
			{
				Log.Message("[Harmony3StrictCompat] VQE Ancients archogen injector now has its own draw method: occupant draw fix not applied, remove it");
				return;
			}
			var parms = preRender?.GetParameters();
			uncached = preRenderResults != null && parms?.Length == 4 && parms[3].ParameterType == typeof(bool) && preRender.ReturnType == preRenderResults.FieldType;
			def.comps.Add(new CompProperties { compClass = typeof(CompDrawHeldPawn) });
		}

		internal static void Draw(ThingWithComps pod)
		{
			var rot = pod.Rotation;
			if (rot == Rot4.North) return;
			var held = ((IThingHolder)pod).GetDirectlyHeldThings();
			Pawn pawn = null;
			for (int i = 0; i < held.Count && pawn == null; i++) pawn = held[i] as Pawn;
			if (pawn == null) return;

			// South: window at the centre of the texture. West / east: narrow slanted window up and to the side.
			var center = pod.DrawPos;
			var loc = center + (rot == Rot4.South ? new Vector3(0f, 0f, -0.25f) : new Vector3(rot == Rot4.West ? -0.5f : 0.5f, 0f, 0.25f));
			var renderer = pawn.Drawer.renderer;
			if (uncached)
			{
				// RenderPawnAt uses a pre-render result that is already there; this one is made with disableCache.
				renderer.EnsureGraphicsInitialized();
				preRenderArgs[0] = loc; preRenderArgs[1] = rot; preRenderArgs[2] = true; preRenderArgs[3] = true;
				preRenderResults.SetValue(renderer, preRender.Invoke(renderer, preRenderArgs));
			}
			renderer.RenderPawnAt(loc, rot, neverAimWeapon: true);

			if (Front(pod, rot) is not { } front) return;
			// A pawn's render layers reach one altitude step above its own layer, so the pod front goes above that.
			var graphic = pod.Graphic;
			var pos = center + graphic.DrawOffset(rot);
			pos.y = AltitudeLayer.LayingPawn.AltitudeFor() + Altitudes.AltInc * 1.5f;
			GenDraw.DrawMeshNowOrLater(graphic.MeshAt(rot), pos, Quaternion.identity, front, drawNow: false);
		}

		static Material Front(Thing pod, Rot4 rot)
		{
			int i = rot.AsInt;
			if (frontTried[i]) return fronts[i];
			frontTried[i] = true;
			try { fronts[i] = MakeFront(pod, rot); }
			catch (Exception e) { Log.Warning($"[Harmony3StrictCompat] archogen injector window mask ({rot.ToStringHuman()}) not made, occupant is drawn in front of the pod: {e.Message}"); }
			return fronts[i];
		}

		static Material MakeFront(Thing pod, Rot4 rot)
		{
			string[] sides = rot == Rot4.South ? ["_south"] : rot == Rot4.West ? ["_west", "_east"] : ["_east", "_west"];
			string file = sides.SelectMany(side => pod.def.modContentPack.foldersToLoadDescendingOrder
				.Select(dir => Path.Combine(dir, "Textures", pod.def.graphicData.texPath + side + ".png"))).FirstOrDefault(File.Exists)
				?? throw new FileNotFoundException("texture png not found");
			var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true);
			if (!tex.LoadImage(File.ReadAllBytes(file))) throw new InvalidDataException("could not decode " + file);
			int w = tex.width, h = tex.height;
			var px = tex.GetPixels32();
			bool Dark(int i) => px[i].a > 200 && px[i].r < 40 && px[i].g < 40 && px[i].b < 40;

			// A point inside the window, as a fraction of the texture from its top left: south 255,190 of 512x384;
			// west 125,190 of 384x512. Pixel rows come bottom-up; the other three corners' mirror points are tried
			// too, in case the rows are top-down or the file is the mirrored side.
			int sx = (int)(w * (rot == Rot4.South ? 0.498f : 0.326f)), sy = (int)(h * (rot == Rot4.South ? 0.495f : 0.371f));
			int[] seeds = [(h - 1 - sy) * w + sx, sy * w + sx, (h - 1 - sy) * w + w - 1 - sx, sy * w + w - 1 - sx];
			int seed = seeds.FirstOrFallback(Dark, -1);
			if (seed < 0) throw new InvalidDataException("no window found in " + file);
			var open = new Stack<int>();
			open.Push(seed);
			px[seed].a = 0;
			int cut = 1;
			while (open.Count > 0)
			{
				int i = open.Pop(), x = i % w;
				foreach (int n in (int[])[i - w, i + w, x > 0 ? i - 1 : -1, x < w - 1 ? i + 1 : -1])
					if (n >= 0 && n < px.Length && Dark(n)) { px[n].a = 0; cut++; open.Push(n); }
			}
			// South cuts about 4% of the texture, west about 1%. Far more means the fill leaked into the outline.
			if (cut < 300 || cut > px.Length / 10) throw new InvalidDataException($"window fill cut {cut} of {px.Length} pixels in {file}");
			tex.SetPixels32(px);
			tex.Apply(true);
			tex.name = Path.GetFileNameWithoutExtension(file) + "_WindowCut";
			var baseMat = pod.Graphic.MatAt(rot, pod);
			return MaterialPool.MatFrom(tex, baseMat.shader, baseMat.color);
		}
	}

	// Vanilla GenUI.GetSizeCached (behind GetWidthCached / GetHeightCached) keys its size cache by the text only, so
	// the first font a string is measured in wins for every later caller. The drafted underline under a map pawn label
	// takes its width from GetWidthCached in Tiny font; "White" (a colonist's name and a colour name measured in a
	// bigger font elsewhere) got a line about twice the name's width (2026-12-10). Same cache, keyed by font and text;
	// same clear rules, and ClearLabelWidthCache clears it too.
	internal static class TextSizeCachePerFont
	{
		static readonly Dictionary<(GameFont, string), Vector2> sizes = new();

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("Verse.GenUI:GetSizeCached") is not { } size
				|| Harmony3StrictCompatMod.Target("Verse.GenUI:ClearLabelWidthCache") is not { } clear) return;
			harmony.Patch(size, prefix: new HarmonyMethod(typeof(TextSizeCachePerFont), nameof(SizeForFont)));
			harmony.Patch(clear, postfix: new HarmonyMethod(typeof(TextSizeCachePerFont), nameof(Clear)));
		}

		static bool SizeForFont(string s, ref Vector2 __result)
		{
			if (sizes.Count > 2000 || (Time.frameCount % 40000 == 0 && sizes.Count > 100))
				sizes.Clear();
			var key = (Text.Font, s.StripTags());
			if (!sizes.TryGetValue(key, out __result))
				sizes[key] = __result = Text.CalcSize(key.Item2);
			return false;
		}

		static void Clear() => sizes.Clear();
	}

	// Comfort Bunny draws the child's own small hands on the toy in its carry, hug, play and ride-hug poses. Its idle
	// cuddles run on top of vanilla Wait / Wait_Wander / Wait_MaintainPosture, which Flourish - Everyday Animations
	// animates with hand poses (idle, cold, heat, pain ...), so a second, larger pair of Flourish hands floated beside
	// the hugged toy (2026-12-10). Skip Flourish's hands layer for a pawn while the toy is drawn in a pose with hands;
	// back carry, bed and desk poses have no toy hands and keep Flourish's.
	internal static class ToyHandsReplaceFlourishHands
	{
		static Func<Pawn, int> pose;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("ComfortBunny.Bunny:Pose") is not MethodInfo poseMethod
				|| Harmony3StrictCompatMod.Target("YayoAnimation.HarmonyPatches.PawnPatches.HandsPatch:DrawLayer") is not { } drawLayer) return;
			// Bunny.Pose returns the mod's BunnyPose enum; read it as its underlying int.
			var read = new System.Reflection.Emit.DynamicMethod("ComfortBunnyPose", typeof(int), new[] { typeof(Pawn) }, typeof(ToyHandsReplaceFlourishHands).Module, true);
			var il = read.GetILGenerator();
			il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
			il.Emit(System.Reflection.Emit.OpCodes.Call, poseMethod);
			il.Emit(System.Reflection.Emit.OpCodes.Ret);
			pose = (Func<Pawn, int>)read.CreateDelegate(typeof(Func<Pawn, int>));
			harmony.Patch(drawLayer, prefix: new HarmonyMethod(typeof(ToyHandsReplaceFlourishHands), nameof(SkipWhenToyHasHands)));
		}

		// BunnyPose: Carry 1, Hug 2, Play 7, RideHug 9 draw the toy's hands.
		static bool SkipWhenToyHasHands(Pawn __0)
		{
			if (__0 == null) return true;
			int p = pose(__0);
			return p != 1 && p != 2 && p != 7 && p != 9;
		}
	}

	// World Map in Motion's land, wave and life layers (WorldDrawLayer_Land / _Waves / _Life) are surface layers that
	// say VisibleWhenLayerNotSelected false. Vanilla builds dirty world layers in a loading screen only while a terrain
	// layer is dirty and only the visible ones; any other layer builds inside its first Render. Loaded in orbit, the
	// surface is not the selected layer, so the three are skipped and all build in the one frame that first shows the
	// surface: a hard stutter when zooming from orbit to the planet (2026-12-10). Build them at the end of the load
	// instead, behind the loading screen. Their own ShouldRegenerate (settings mask, season key) still decides later
	// rebuilds.
	internal static class WorldMapInMotionBuiltOnLoad
	{
		internal static void Init(Harmony harmony)
		{
			if (AccessTools.TypeByName("WorldMapLife.WorldDrawLayer_Land") == null) return;
			var postfix = new HarmonyMethod(typeof(WorldMapInMotionBuiltOnLoad), nameof(Queue));
			foreach (var name in new[] { "Verse.Game:LoadGame", "Verse.Game:InitNewGame" })
				if (Harmony3StrictCompatMod.Target(name) is { } method)
					harmony.Patch(method, postfix: postfix);
		}

		static void Queue() => LongEventHandler.ExecuteWhenFinished(Build);

		static void Build()
		{
			if (Find.World?.renderer == null || Find.WorldGrid == null) return;
			long start = System.Diagnostics.Stopwatch.GetTimestamp();
			var built = new List<string>();
			foreach (var planetLayer in Find.WorldGrid.PlanetLayers.Values)
				foreach (var layer in planetLayer.WorldDrawLayers)
				{
					if (layer.GetType().Namespace != "WorldMapLife" || !layer.ShouldRegenerate) continue;
					try
					{
						layer.RegenerateNow();
						built.Add(layer.GetType().Name);
					}
					catch (Exception e)
					{
						Log.Error("[Harmony3StrictCompat] World Map in Motion: building " + layer.GetType().Name + " on load failed: " + e);
					}
				}
			if (built.Count == 0) return;
			double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
			Log.Message($"[Harmony3StrictCompat] World Map in Motion: built {string.Join(", ", built)} during load in {ms:F0} ms");
		}
	}

	// World Map in Motion draws a flying gravship's trail, glow and spark at cruise height, about 15 tile widths above
	// the planet (tile size * 7 * 2.2), but the ship itself stays vanilla's icon at Gravship.DrawPos, on the surface.
	// Seen at an angle the two drift apart as the camera moves (2026-12-13). Height factor 0 puts the trail at the
	// ship. The method's other 2.2 is the launch ring's Pow exponent; only the height factor is followed by a mul.
	// The spark and glow also sit about 3 tile widths behind that point (0.42 of the ship size), and the landing glow as
	// far ahead (0.4), at the tail and nose of the mod's own ship art. Vanilla's icon keeps its screen size, so zoomed in
	// they show beside it (2026-12-15). Offset 0 puts them under the icon's centre.
	// Vanilla flies a ship that changes planet layer entirely on the destination layer (GravshipUtility moves its
	// tile there) and hides the icon while another layer is viewed. The mod drew the trail in both views, so a flight
	// to an asteroid showed a trail without a ship in the planet view. No trail where vanilla hides the ship.
	internal static class WorldMapInMotionTrailOnShip
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("WorldMapLife.WMLLife:DrawFlight") is { } flight)
				harmony.Patch(flight, transpiler: new HarmonyMethod(typeof(WorldMapInMotionTrailOnShip), nameof(Transpiler)));
			if (Harmony3StrictCompatMod.Target("WorldMapLife.WMLLife:GravshipWay") is { } way)
				harmony.Patch(way, postfix: new HarmonyMethod(typeof(WorldMapInMotionTrailOnShip), nameof(OnlyWhereShipShows)));
		}

		// Same layer test as vanilla's WorldObjectSelectionUtility.HiddenBehindTerrainNow.
		static void OnlyWhereShipShows(Gravship __0, ref bool __result) =>
			__result = __result && (__0.VisibleInBackground || __0.Tile.Layer == PlanetLayer.Selected);

		static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
		{
			var codes = instructions.ToList();
			var heights = codes.Where((c, i) => c.opcode == OpCodes.Ldc_R4 && c.operand is float f && f == 2.2f
				&& i + 1 < codes.Count && codes[i + 1].opcode == OpCodes.Mul).ToList();
			if (heights.Count != 1)
			{
				Log.Error($"[Harmony3StrictCompat] World Map in Motion: expected 1 flight height factor, found {heights.Count}: gravship trail not moved to the ship");
				return codes;
			}
			heights[0].operand = 0f;
			// heading * (size * 0.42) and heading * (size * 0.4)
			var scale = AccessTools.Method(typeof(Vector3), "op_Multiply", [typeof(Vector3), typeof(float)]);
			var offsets = codes.Where((c, i) => c.opcode == OpCodes.Ldc_R4 && i + 2 < codes.Count
				&& codes[i + 1].opcode == OpCodes.Mul && codes[i + 2].Calls(scale)).ToList();
			if (offsets.Count != 2)
			{
				Log.Error($"[Harmony3StrictCompat] World Map in Motion: expected 2 glow offsets along the heading, found {offsets.Count}: gravship spark not centred on the ship");
				return codes;
			}
			foreach (var offset in offsets) offset.operand = 0f;
			return codes;
		}
	}

	// The ranch outpost works out its products each time its text is drawn, and rolls eggCountRange every time. An animal
	// with a range (foundry beetle 1~2) shows an egg number that flickers between the low and the high amount, and the
	// delivery is one more such roll (2026-12-13). Transpiler: the range's average replaces the roll, in both places.
	internal static class RanchAverageEggCount
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("VOEAdditionalOutposts.Outpost_Ranch:get_ResultOptions") is { } products)
				harmony.Patch(products, transpiler: new HarmonyMethod(typeof(RanchAverageEggCount), nameof(Transpiler)));
		}

		static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
		{
			var codes = instructions.ToList();
			var roll = AccessTools.PropertyGetter(typeof(IntRange), nameof(IntRange.RandomInRange));
			var rolls = codes.Where(c => c.Calls(roll)).ToList();
			if (rolls.Count != 1)
			{
				Log.Error($"[Harmony3StrictCompat] VOE Additional Outposts: expected 1 egg count roll, found {rolls.Count}: ranch egg number still flickers");
				return codes;
			}
			// Average is a float; the conv.r4 that follows the roll leaves it as it is.
			rolls[0].operand = AccessTools.PropertyGetter(typeof(IntRange), nameof(IntRange.Average));
			return codes;
		}
	}

	// Hospitality (personal tweak): half of a guest's visit score is the mood gained since arrival, and the arrival mood is
	// raised by up to 0.25 for good goodwill. Guests of an allied faction who arrive happy cannot gain enough, so a group
	// leaving at 100% mood gets "Their stay was okay. (Score: 37)", and since the score is also the goodwill target, the
	// visit costs goodwill (2026-12-14). Postfix: the score is the guest's current mood, so 50% shows as 0, 75% as 50 and
	// 100% as 100. A guest without a mood need keeps Hospitality's 0.
	internal static class HospitalityScoreLeavingMood
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("Hospitality.LordToil_VisitPoint:GetVisitScore") is { } score)
				harmony.Patch(score, postfix: new HarmonyMethod(typeof(HospitalityScoreLeavingMood), nameof(Postfix)));
		}

		static void Postfix(Pawn pawn, ref float __result)
		{
			if (pawn.needs?.mood is { } mood) __result = mood.CurLevel;
		}
	}

	// VFE Medieval 2: a pawn at the training dummy has its weapon drawn by the job's own copy of vanilla
	// DrawEquipmentAiming, which still reads Graphic.MatSingle. For a Graphic_Random weapon (every Odyssey unique weapon)
	// that getter picks a random skin on each call, so the skin changed every frame (unique charge rifle, 2026-12-14).
	// Vanilla uses MatSingleFor(eq), the skin that belongs to the item. Transpiler: both reads do the same.
	internal static class TrainingDummyWeaponSkin
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("VFEMedieval.JobDriver_TrainAtDummy:DrawEquipmentAiming") is { } draw)
				harmony.Patch(draw, transpiler: new HarmonyMethod(typeof(TrainingDummyWeaponSkin), nameof(Transpiler)));
		}

		static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
		{
			var codes = instructions.ToList();
			var random = AccessTools.PropertyGetter(typeof(Graphic), nameof(Graphic.MatSingle));
			var own = AccessTools.Method(typeof(Graphic), nameof(Graphic.MatSingleFor));
			int found = codes.Count(c => c.Calls(random));
			if (found != 2)
			{
				Log.Error($"[Harmony3StrictCompat] VFE Medieval 2 training dummy: expected 2 MatSingle reads, found {found}: unique weapon skins still flicker");
				return codes;
			}
			for (int i = codes.Count - 1; i >= 0; i--)
				if (codes[i].Calls(random))
				{
					codes[i].operand = own;
					codes.Insert(i, new CodeInstruction(OpCodes.Ldarg_1).MoveLabelsFrom(codes[i])); // eq
				}
			return codes;
		}
	}

	// VGE keeps the launch being ordered (destination not yet picked) in the static
	// Dialog_BeginRitual_ShowRitualBeginWindow_Patch.state and clears it only when that order ends: tile picked or
	// cancelled, launch dialog closed, ritual applied. Loading a save in the middle of an order leaves it set, holding
	// the console of the game that was left. Gravship Fleet then refuses every launch with "Another gravship is being
	// given its destination" (Patch_FinishOrderingBeforeStartingAnother) until the game restarts (2026-12-10). No order
	// survives a load, so clear it when a game is loaded or started.
	internal static class GravshipLaunchStateClearedOnLoad
	{
		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("VanillaGravshipExpanded.Dialog_BeginRitual_ShowRitualBeginWindow_Patch:ClearLaunchState") is not { } clear) return;
			var prefix = new HarmonyMethod(clear);
			foreach (var name in new[] { "Verse.Game:LoadGame", "Verse.Game:InitNewGame" })
				if (Harmony3StrictCompatMod.Target(name) is { } method)
					harmony.Patch(method, prefix: prefix);
		}
	}

	public class CompDrawHeldPawn : ThingComp
	{
		public override void PostDraw() => VqeaInjectorPawn.Draw(parent);
	}

	// Fortifications - Industrial hydrant (FT_FirefoamPopper): its description says it pops when it detects fire, but
	// it only has the manual "Trigger" job. This comp (added by 1.7/Patches/FortificationsIndustrial_HydrantAutoTrigger.xml)
	// is the vanilla popper's CompProximityFuse (fire reachable within 3 cells, checked every 250 ticks) with the
	// hydrant's own burst (Fortified.CompUseEffect_Extinguish needs a pawn, so the same explosion is made here) and
	// its fuel cost per use. Under one use of fuel it does nothing.
	public class CompHydrantFireTrigger : ThingComp
	{
		CompRefuelable fuel;
		float cost = 10f;

		public override void PostSpawnSetup(bool respawningAfterLoad)
		{
			fuel = parent.GetComp<CompRefuelable>();
			if (parent.GetComp<CompUsable>() is { } usable && Traverse.Create(usable.props).Field("fuelCostsPerUse") is { } f && f.FieldExists())
				cost = f.GetValue<int>();
		}

		public override void CompTick()
		{
			if (!parent.IsHashIntervalTick(250) || !parent.Spawned || fuel == null || fuel.Fuel < cost) return;
			if (GenClosest.ClosestThingReachable(parent.Position, parent.Map, ThingRequest.ForDef(ThingDefOf.Fire), PathEndMode.OnCell,
				TraverseParms.For(TraverseMode.NoPassClosedDoors), 3f) == null) return;
			GenExplosion.DoExplosion(parent.Position, parent.Map, parent.def.specialDisplayRadius, DamageDefOf.Extinguish, null, 999,
				explosionSound: SoundDefOf.Explosion_FirefoamPopper, weapon: parent.def, postExplosionSpawnThingDef: ThingDefOf.Filth_FireFoam,
				postExplosionSpawnChance: 1f, postExplosionSpawnThingCount: 1, applyDamageToExplosionCellsNeighbors: true);
			fuel.ConsumeFuel(cost);
		}
	}
	// Weathering + Cleaning Area Relaunched: Weathering's "Automatic restoration" setting offers Off / Home area /
	// Restore zone. Colonists who clean carry the restore orders out, and with Cleaning Area Relaunched they clean a
	// separate area, so a fourth choice "Cleaning area" (stored as autoRestore 3) restores inside that area.
	// Weathering itself only knows modes 0-2: WeatheringMod.Push would turn 3 into Off, so a postfix maps it to Home
	// mode (1) and sets useClean, and the four AutoRestore methods that fetch AreaManager.Home for Home mode get the
	// cleaning area instead (transpiler, one get_Home call each). Without this fix a stored 3 reads as Off.
	static class WeatheringRestoreInCleaningArea
	{
		static readonly string[] Keys = ["WX_AutoOff", "WX_AutoHome", "WX_AutoZone", "H3SC_WeatheringAutoClean"];
		static System.Reflection.FieldInfo settings, autoRestore, mode;
		static Func<Map, Area> cleanArea;
		static bool useClean;

		internal static void Init(Harmony harmony)
		{
			if (Harmony3StrictCompatMod.Target("Weathering.Host.WeatheringMod:Push") is not { } push) return;
			if (Harmony3StrictCompatMod.Target("CleaningAreaRelaunched.CleaningAreaRelaunched_Util:GetCleanArea") is not { } get) return;
			var choice = Harmony3StrictCompatMod.Target("Weathering.Host.SettingsWindow:Choice");
			MethodInfo[] readers = [.. new[] { "Wanted", "WantedCell", "Step", "StepCells" }.Select(n => Harmony3StrictCompatMod.Target("Weathering.Upkeep.AutoRestore:" + n))];
			settings = AccessTools.Field(push.DeclaringType, "settings");
			autoRestore = AccessTools.Field("Weathering.Host.WeatheringSettings:autoRestore");
			mode = AccessTools.Field("Weathering.Upkeep.AutoRestore:Mode");
			if (choice == null || readers.Contains(null) || settings == null || autoRestore == null || mode == null)
			{
				Log.Error("[Harmony3StrictCompat] Weathering cleaning area choice: a Weathering member is gone, fix not applied");
				return;
			}
			cleanArea = AccessTools.MethodDelegate<Func<Map, Area>>(get);
			foreach (var reader in readers)
				harmony.Patch(reader, transpiler: new HarmonyMethod(typeof(WeatheringRestoreInCleaningArea), nameof(HomeToClean)));
			harmony.Patch(push, postfix: new HarmonyMethod(typeof(WeatheringRestoreInCleaningArea), nameof(Pushed)));
			harmony.Patch(choice, prefix: new HarmonyMethod(typeof(WeatheringRestoreInCleaningArea), nameof(FourChoices)));
		}

		static void FourChoices(string key, ref string[] keys)
		{
			if (key == "WX_AutoRestore") keys = Keys;
		}

		static void Pushed(object __instance)
		{
			useClean = settings.GetValue(__instance) is { } s && (int)autoRestore.GetValue(s) == 3;
			if (useClean) mode.SetValue(null, 1);
		}

		static Area CleanOrHome(AreaManager areas) => useClean ? cleanArea(areas.map) ?? areas.Home : areas.Home;

		static IEnumerable<CodeInstruction> HomeToClean(IEnumerable<CodeInstruction> instructions)
		{
			var home = AccessTools.PropertyGetter(typeof(AreaManager), nameof(AreaManager.Home));
			int replaced = 0;
			foreach (var ins in instructions)
			{
				if (ins.Calls(home))
				{
					replaced++;
					ins.opcode = System.Reflection.Emit.OpCodes.Call;
					ins.operand = AccessTools.Method(typeof(WeatheringRestoreInCleaningArea), nameof(CleanOrHome));
				}
				yield return ins;
			}
			if (replaced != 1)
				Log.Error($"[Harmony3StrictCompat] Weathering cleaning area choice: expected 1 AreaManager.Home read, found {replaced}");
		}
	}
}

#if EH_DEV
using System;
using System.Linq;
using System.Reflection;
using EndlessHorizon.Api;
using HarmonyLib;
using LudeonTK;
using RimWorld;
using Verse;

namespace EndlessHorizon
{
    internal static class SurveillanceShiftProbe
    {
        [DebugAction("Endless Horizon", "SS: limited awareness on/off (SV-01)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ToggleLimitedAwareness()
        {
            Type state = AccessTools.TypeByName("SurveillanceShift.State");
            var field = state == null ? null : AccessTools.Field(state, "AwarenessMode");
            if (field == null)
            {
                Log.Message($"{HorizonLog.Prefix}EH_SS no Surveillance Shift");
                return;
            }
            object now = field.GetValue(null);
            string next = now.ToString() == "LimitedAwareness" ? "AreaOmniscience" : "LimitedAwareness";
            field.SetValue(null, Enum.Parse(field.FieldType, next));
            Log.Message($"{HorizonLog.Prefix}EH_SS mode {now} -> {next}");
        }

        [DebugAction("Endless Horizon", "SS: report (SV-01)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void Report()
        {
            Map map = Find.CurrentMap;
            Type state = AccessTools.TypeByName("SurveillanceShift.State");
            object mode = state == null ? "absent" : AccessTools.Field(state, "AwarenessMode")?.GetValue(null);
            HorizonState s = HorizonRegistry.Peek(map);
            string drawn = s == null ? "none" : s.LastDrawnChunks.ToString();
            Log.Message($"{HorizonLog.Prefix}EH_SS report mode={mode} aside={Compat_SurveillanceShift.IsAside(map)} external={ExtensionMaps.ExternalOwner(map) ?? "-"} "
                + $"active={HorizonInfo.IsActive(map)} built={HorizonInfo.IsBuilt(map)} ring={(s != null ? "yes" : "no")} drawnSinceLast={drawn} planes={Compat_SurveillanceShift.PlanesDrawn} "
                + $"state={HorizonExtensions.StateOf("surveillanceshift")} coverDrawn={Compat_SurveillanceShift.CoverDrawn} planning={Planning() ?? "absent"} planDrawn={Compat_SurveillanceShift.PlanDrawn} "
                + Compat_SurveillanceShift.CoverSummary(map));
            if (s != null) s.LastDrawnChunks = -1;
        }

        private static PropertyInfo PlanningActive => AccessTools.Property(AccessTools.TypeByName("SurveillanceShift.PlanningMode"), "Active");

        private static string Planning() => PlanningActive?.GetValue(null)?.ToString();

        [DebugAction("Endless Horizon", "SS: planning mode on/off (CP-02)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void TogglePlanning()
        {
            MethodInfo manual = AccessTools.Method(AccessTools.TypeByName("SurveillanceShift.PlanningMode"), "Manual", new[] { typeof(bool) });
            if (manual == null || PlanningActive == null)
            {
                Log.Message($"{HorizonLog.Prefix}EH_SS planning failed=PlanningMode.Manual not found");
                return;
            }
            bool was = (bool)PlanningActive.GetValue(null);
            manual.Invoke(null, new object[] { !was });
            Log.Message($"{HorizonLog.Prefix}EH_SS planning {was} -> {PlanningActive.GetValue(null)}");
        }

        [DebugAction("Endless Horizon", "SS: cover or step aside (SV-02)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ToggleWay()
        {
            var was = Compat_SurveillanceShift.Use;
            Compat_SurveillanceShift.Use = was == Compat_SurveillanceShift.Way.Cover ? Compat_SurveillanceShift.Way.Aside : Compat_SurveillanceShift.Way.Cover;
            Log.Message($"{HorizonLog.Prefix}EH_SS way {was} -> {Compat_SurveillanceShift.Use}");
        }

        [DebugAction("Endless Horizon", "SS: colonist to the edge (SV-02)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ColonistToEdge()
        {
            Map map = Find.CurrentMap;
            Pawn pawn = map.mapPawns.FreeColonistsSpawned.FirstOrDefault();
            bool made = pawn == null;
            IntVec3 from = pawn?.Position ?? map.Center;
            IntVec3 best = IntVec3.Invalid;
            float bestDist = float.MaxValue;
            var boundary = HorizonSpace.BoundaryCells(map);
            for (int i = 0; i < boundary.Count; i++)
            {
                IntVec3 b = boundary[i];
                foreach (IntVec3 dir in GenAdj.CardinalDirections)
                {
                    if (!HorizonSpace.IsOutside(map, b + dir)) continue;
                    IntVec3 target = b - dir * 4;
                    if (!HorizonSpace.IsPlayable(map, target) || !target.Standable(map)) continue;
                    float d = (target - from).LengthHorizontalSquared;
                    if (d < bestDist) { bestDist = d; best = target; }
                }
            }
            if (!best.IsValid)
            {
                Log.Message($"{HorizonLog.Prefix}EH_SS moved none: no standable cell near the edge");
                return;
            }
            if (made) pawn = (Pawn)GenSpawn.Spawn(PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer), best, map);
            else
            {
                pawn.Position = best;
                pawn.Notify_Teleported(true, true);
            }
            Type fog = AccessTools.TypeByName("SurveillanceShift.MapComponent_FogOfWar");
            MapComponent comp = fog == null ? null : map.components.FirstOrDefault(c => fog.IsInstanceOfType(c));
            var recalc = fog == null ? null : AccessTools.Method(fog, "RecalculateVisibility");
            if (comp != null && recalc != null) recalc.Invoke(comp, new object[recalc.GetParameters().Length]);
            Compat_SurveillanceShift.LookAgain(map);
            Log.Message($"{HorizonLog.Prefix}EH_SS moved {pawn.LabelShort}{(made ? " (new)" : "")} to {best.x},{best.z} sight={(comp != null ? "recalculated" : "not")} radius={SightRadius(pawn)}");
        }

        [DebugAction("Endless Horizon", "SS: old band quad on/off (SV-05)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ToggleBandQuad()
        {
            Compat_SurveillanceShift.WholeBandQuad = !Compat_SurveillanceShift.WholeBandQuad;
            Compat_SurveillanceShift.ForgetBandQuads(Find.CurrentMap);
            Log.Message($"{HorizonLog.Prefix}EH_SS bandQuad old={Compat_SurveillanceShift.WholeBandQuad}");
        }

        [DebugAction("Endless Horizon", "SS: colonist to the south edge (SV-05)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ColonistToSouthEdge()
        {
            Map map = Find.CurrentMap;
            Pawn pawn = map.mapPawns.FreeColonistsSpawned.FirstOrDefault();
            if (pawn == null)
            {
                Log.Message($"{HorizonLog.Prefix}EH_SS moved none: no colonist");
                return;
            }
            IntVec3 best = IntVec3.Invalid;
            float bestDist = float.MaxValue;
            foreach (IntVec3 b in HorizonSpace.BoundaryCells(map))
            {
                if (!HorizonSpace.IsOutside(map, b + IntVec3.South)) continue;
                IntVec3 target = b + IntVec3.North * 2;
                if (!HorizonSpace.IsPlayable(map, target) || !target.Standable(map)) continue;
                float d = Math.Abs(target.x - pawn.Position.x) + Math.Abs(target.z - pawn.Position.z) * 0.001f;
                if (d < bestDist) { bestDist = d; best = target; }
            }
            if (!best.IsValid)
            {
                Log.Message($"{HorizonLog.Prefix}EH_SS moved none: no standable cell near the south edge");
                return;
            }
            pawn.Position = best;
            pawn.Notify_Teleported(true, true);
            Type fog = AccessTools.TypeByName("SurveillanceShift.MapComponent_FogOfWar");
            MapComponent comp = fog == null ? null : map.components.FirstOrDefault(c => fog.IsInstanceOfType(c));
            var recalc = fog == null ? null : AccessTools.Method(fog, "RecalculateVisibility");
            if (comp != null && recalc != null) recalc.Invoke(comp, new object[recalc.GetParameters().Length]);
            Compat_SurveillanceShift.LookAgain(map);
            Log.Message($"{HorizonLog.Prefix}EH_SS moved {pawn.LabelShort} to {best.x},{best.z} sight={(comp != null ? "recalculated" : "not")}");
        }

        [DebugAction("Endless Horizon", "SS: lookout at the edge (SV-03)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void LookoutAtEdge()
        {
            Map map = Find.CurrentMap;
            ThingDef def = DefDatabase<ThingDef>.GetNamedSilentFail("SS_Lookout");
            JobDef man = DefDatabase<JobDef>.GetNamedSilentFail("SS_ManWatchtower");
            Pawn pawn = map.mapPawns.FreeColonistsSpawned.FirstOrDefault();
            if (def == null || man == null || pawn == null)
            {
                Log.Message($"{HorizonLog.Prefix}EH_SS lookout none: def={def != null} job={man != null} colonist={pawn != null}");
                return;
            }
            IntVec3 best = IntVec3.Invalid;
            float bestDist = float.MaxValue;
            var boundary = HorizonSpace.BoundaryCells(map);
            for (int i = 0; i < boundary.Count; i++)
            {
                IntVec3 b = boundary[i];
                foreach (IntVec3 dir in GenAdj.CardinalDirections)
                {
                    if (!HorizonSpace.IsOutside(map, b + dir)) continue;
                    IntVec3 at = b - dir * 6;
                    if (!Clear(map, def, at)) continue;
                    float d = (at - pawn.Position).LengthHorizontalSquared;
                    if (d < bestDist) { bestDist = d; best = at; }
                }
            }
            if (!best.IsValid)
            {
                Log.Message($"{HorizonLog.Prefix}EH_SS lookout none: no clear site near the edge");
                return;
            }
            Thing tower = ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);
            tower.SetFaction(Faction.OfPlayer);
            GenSpawn.Spawn(tower, best, map, Rot4.North, WipeMode.Vanish);
            pawn.Position = tower.InteractionCell;
            pawn.Notify_Teleported(true, true);
            pawn.jobs.StartJob(JobMaker.MakeJob(man, tower), Verse.AI.JobCondition.InterruptForced);
            Log.Message($"{HorizonLog.Prefix}EH_SS lookout at {best.x},{best.z} pawn={pawn.LabelShort} job={pawn.CurJobDef?.defName}");
        }

        private static bool Clear(Map map, ThingDef def, IntVec3 at)
        {
            foreach (IntVec3 c in GenAdj.OccupiedRect(at, Rot4.North, def.size))
            {
                if (!HorizonSpace.IsPlayable(map, c) || !c.Standable(map) || c.GetEdifice(map) != null) return false;
            }
            IntVec3 inter = ThingUtility.InteractionCellWhenAt(def, at, Rot4.North, map);
            return HorizonSpace.IsPlayable(map, inter) && inter.Standable(map);
        }

        [DebugAction("Endless Horizon", "SS: 20 colonists along the edge (SV-02)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void ColonistsAlongEdge()
        {
            Map map = Find.CurrentMap;
            var spots = new System.Collections.Generic.List<IntVec3>();
            var boundary = HorizonSpace.BoundaryCells(map);
            const int want = 20;
            int stride = Math.Max(1, boundary.Count / want), next = 0;
            for (int k = 0; k < boundary.Count && spots.Count < want; k++)
            {
                if (k < next) continue;
                IntVec3 b = boundary[k];
                foreach (IntVec3 dir in GenAdj.CardinalDirections)
                {
                    if (!HorizonSpace.IsOutside(map, b + dir)) continue;
                    IntVec3 target = b - dir * 4;
                    if (!HorizonSpace.IsPlayable(map, target) || !target.Standable(map) || spots.Contains(target)) continue;
                    spots.Add(target);
                    next = k + stride;
                    break;
                }
            }
            var colonists = map.mapPawns.FreeColonistsSpawned.ToList();
            for (int i = 0; i < spots.Count; i++)
            {
                if (i < colonists.Count)
                {
                    colonists[i].Position = spots[i];
                    colonists[i].Notify_Teleported(true, true);
                }
                else GenSpawn.Spawn(PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer), spots[i], map);
            }
            Type fog = AccessTools.TypeByName("SurveillanceShift.MapComponent_FogOfWar");
            MapComponent comp = fog == null ? null : map.components.FirstOrDefault(c => fog.IsInstanceOfType(c));
            var recalc = fog == null ? null : AccessTools.Method(fog, "RecalculateVisibility");
            if (comp != null && recalc != null) recalc.Invoke(comp, new object[recalc.GetParameters().Length]);
            Compat_SurveillanceShift.LookAgain(map);
            Log.Message($"{HorizonLog.Prefix}EH_SS spread {spots.Count} colonists={map.mapPawns.FreeColonistsSpawned.Count}");
        }

        [DebugAction("Endless Horizon", "SS: close the new faction dialog (tests)", allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void CloseNewFaction()
        {
            int closed = 0;
            for (int round = 0; round < 40; round++)
            {
                Window w = Find.WindowStack.Windows.FirstOrDefault(x => x.GetType().Name == "Dialog_NewFactionSpawning");
                if (w == null) break;
                Find.WindowStack.TryRemove(w, false);
                closed++;
            }
            Log.Message($"{HorizonLog.Prefix}EH_SS closed {closed}");
        }

        private static string SightRadius(Pawn pawn)
        {
            var radius = AccessTools.Method(AccessTools.TypeByName("SurveillanceShift.State"), "SightRadius", new[] { typeof(Pawn) });
            return radius == null ? "?" : radius.Invoke(null, new object[] { pawn }).ToString();
        }
    }
}
#endif

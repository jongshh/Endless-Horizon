using System;
using System.Runtime.CompilerServices;
using Verse;

namespace EndlessHorizon
{
    internal static class ExtensionFilters
    {
        private sealed class Answer
        {
            internal bool Away;
            internal int Asked;
        }

        private static readonly ConditionalWeakTable<Map, Answer> answers = new ConditionalWeakTable<Map, Answer>();
        private static int asked = 1;
        private static Map asking;

        internal static void Connect() => HorizonActivity.TurnedAway = TurnedAway;

        internal static void AskAgain() => asked++;

        private static bool TurnedAway(Map map)
        {
            if (answers.TryGetValue(map, out Answer answer) && answer.Asked == asked) return answer.Away;
            if (map == asking) return false;
            bool away;
            asking = map;
            try { away = Ask(map); }
            finally { asking = null; }
            if (answer == null) answers.Add(map, answer = new Answer());
            answer.Away = away;
            answer.Asked = asked;
            return away;
        }

        private static bool Ask(Map map)
        {
            foreach (MapFilterRegistration filter in ExtensionRegistry.MapFilters)
            {
                if (filter.Failed || ExtensionRegistry.IsReplaced(filter.Owner)) continue;
                bool shown;
                try { shown = filter.Shown(map); }
                catch (Exception ex)
                {
                    ExtensionRegistry.Fail(filter, ex);
                    AskAgain();
                    continue;
                }
                if (!shown) return true;
            }
            return false;
        }
    }
}

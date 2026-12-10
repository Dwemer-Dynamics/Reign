using System;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using Reign.Client.Platform.Runtime;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Actions;

namespace Reign.Client.Relationships.Campaign
{
    internal static class ReignNativePlayerRelation
    {
        // Native delta actions and absolute setters both raise HeroRelationChanged.
        // Only the callback of the delta action owns an award.
        private sealed class Frame : IDisposable
        {
            internal Frame Parent;
            internal Hero Player;
            internal Hero Observer;
            internal int Before;
            internal bool Consumed;
            public void Dispose() { if (ReferenceEquals(_settled,this)) _settled=Parent; }
        }

        [ThreadStatic] private static Frame _active;
        [ThreadStatic] private static Frame _settled;

        internal static void Install(Harmony harmony)
        {
            var end=new HarmonyMethod(typeof(ReignNativePlayerRelation),nameof(Leave));
            harmony.Patch(AccessTools.Method(typeof(ChangeRelationAction),"ApplyInternal"),
                prefix:new HarmonyMethod(typeof(ReignNativePlayerRelation),nameof(EnterDelta)),finalizer:end);
            harmony.Patch(AccessTools.Method(typeof(ChangeRelationAction),"ApplyInternalBySet"),
                prefix:new HarmonyMethod(typeof(ReignNativePlayerRelation),nameof(EnterAbsolute)),finalizer:end);
        }

        private static void EnterDelta(Hero __0, Hero __1, out Frame __state)
        {
            __state=null;
            Hero player=Hero.MainHero;
            if (player==null || __0==null || __1==null || __0==__1 || (player!=__0 && player!=__1)
                || ReignServices.WorldHistory?.TimelineReady!=true) return;
            Hero observer=player==__0 ? __1 : __0;
            bool settled=false;
            for (var scope=_settled;scope!=null;scope=scope.Parent)
                if (scope.Player==player && (scope.Observer==observer || scope.Observer==null)) { settled=true; break; }
            __state=new Frame { Parent=_active,Player=player,Observer=observer,Consumed=settled,
                Before=settled ? 0 : player.GetBaseHeroRelation(observer) };
            _active=__state;
        }

        private static void EnterAbsolute(out Frame __state)
        {
            __state=null;
            if (_active==null) return;
            __state=new Frame {Parent=_active,Consumed=true};
            _active=__state;
        }

        private static void Leave(Frame __state)
        {
            if (__state!=null && ReferenceEquals(_active,__state)) _active=__state.Parent;
        }

        internal static void ApplySettled(Hero first, Hero second, int amount, bool show)
        {
            using (SettledPair(first,second))
                ChangeRelationAction.ApplyRelationChangeBetweenHeroes(first,second,amount,show);
        }

        internal static IDisposable SettledPair(Hero first, Hero second)
        {
            Hero player=Hero.MainHero;
            return player!=null && (first==player || second==player) ? AlreadySettled(player,first==player ? second : first) : null;
        }

        internal static IDisposable AlreadySettled(Hero player, Hero observer=null)
        {
            _settled=new Frame {Parent=_settled,Player=player,Observer=observer};
            return _settled;
        }

        internal static JObject Consume(Hero first, Hero second, Hero originalFirst, Hero originalSecond, int effectiveChange)
        {
            var frame=_active;
            if (frame==null || frame.Consumed || effectiveChange==0 || !Matches(frame,first,second)
                || !Matches(frame,originalFirst,originalSecond)) return null;
            frame.Consumed=true;
            if (effectiveChange<0 && ReignServices.Ruler?.OwnsNativeExecutionRelations==true) return null;
            int after=frame.Player.GetBaseHeroRelation(frame.Observer);
            if (after!=Math.Max(-100L,Math.Min(100L,(long)frame.Before+effectiveChange))) return null;
            return new JObject {["schema"]="reign-native-player-relation-v1",["observer"]=frame.Observer.StringId,
                ["player"]=frame.Player.StringId,["before"]=frame.Before,["after"]=after,["effectiveChange"]=effectiveChange};
        }

        private static bool Matches(Frame frame,Hero first,Hero second) =>
            (frame.Player==first && frame.Observer==second) || (frame.Player==second && frame.Observer==first);
    }
}

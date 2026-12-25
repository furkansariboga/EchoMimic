using UnityEngine;

namespace EchoMimic
{
    /// <summary>What is going on around a place in the level. Used to choose a line and to label a real phrase.</summary>
    internal static class Moment
    {
        private static int _health;
        private static float _hurtTime = -999f;

        internal static bool MonsterNear(Vector3 at, Enemy except = null)
        {
            foreach (var other in EnemyDirector.instance.enemiesSpawned)
            {
                if (!other || !other.Spawned || !other.Enemy || other.Enemy == except) continue;
                // To everybody else a disguised mimic is a teammate, so nobody runs from it.
                if (other.Enemy.TryGetComponent(out Mimic mimic) && mimic.Disguised) continue;
                if (!other.Enemy.CenterTransform) continue;
                var there = other.Enemy.CenterTransform.position;
                float distance = Vector3.Distance(there, at);
                // Nobody shouts "monster" because of one behind a wall that they do not know about.
                if (distance < 10f && (distance < 3f || !Physics.Linecast(at + Vector3.up * 1.2f, there, LayerMask.GetMask("Default"), QueryTriggerInteraction.Ignore))) return true;
            }
            return false;
        }

        internal static bool SomethingBroke(Vector3 at) =>
            Time.time - WorldEvents.LastBreakTime < 4f && Vector3.Distance(WorldEvents.LastBreak, at) < 10f;

        internal static bool CarriesLoot(PlayerAvatar player) =>
            player.physGrabber && player.physGrabber.grabbed && player.physGrabber.grabbedPhysGrabObject &&
            player.physGrabber.grabbedPhysGrabObject.GetComponent<ValuableObject>();

        /// <summary>Every frame on the player's own PC.</summary>
        internal static void WatchHealth(PlayerAvatar me)
        {
            if (!me.playerHealth) return;
            if (me.playerHealth.health < _health) _hurtTime = Time.time;
            _health = me.playerHealth.health;
        }

        /// <summary>The situation the local player is in while they talk.</summary>
        internal static string Of(PlayerAvatar me)
        {
            var at = me.transform.position;
            if (Time.time - _hurtTime < 3f) return "hurt";
            if (MonsterNear(at)) return "monster";
            if (SomethingBroke(at)) return "broke";
            if (CarriesLoot(me)) return "loot";
            foreach (var other in GameDirector.instance.PlayerList)
                if (other && other != me && !other.isDisabled && Vector3.Distance(other.transform.position, at) < 14f) return "smalltalk";
            // The player takes a disguised mimic for company as well.
            return Mimic.DisguisedNear(at, 14f) ? "smalltalk" : "alone";
        }
    }
}

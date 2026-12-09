using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using HellClock.Character.Enemy;
using HellClock.Damage;
using HellClock.Results;
using HellClock.Skill;
using UnityEngine;

namespace HellClockQoL
{
    /// <summary>Collects damage dealt to enemies and turns it into DPS figures.</summary>
    internal static class DpsMeter
    {
        private struct Hit
        {
            public float Time;
            public double Value;
        }

        private static readonly Queue<Hit> Window = new Queue<Hit>();
        private static double _windowSum;

        public static double TotalDamage { get; private set; }
        public static float CombatSeconds { get; private set; }
        public static double BiggestHit { get; private set; }

        private static float _lastHitTime = -999f;
        private static float _lastTick = -1f;
        private const float CombatGrace = 1.5f;

        public static readonly Dictionary<int, double> DamageBySkill = new Dictionary<int, double>();

        /// <summary>Damage share by damage type, used by the DPS estimate for blessings.</summary>
        public static readonly Dictionary<EDamageTypeDefinition, double> DamageByType = new Dictionary<EDamageTypeDefinition, double>();

        private static readonly Dictionary<int, string> SkillNames = new Dictionary<int, string>();

        public static void Reset()
        {
            Window.Clear();
            _windowSum = 0;
            TotalDamage = 0;
            CombatSeconds = 0;
            BiggestHit = 0;
            _lastHitTime = -999f;
            DamageBySkill.Clear();
            DamageByType.Clear();
        }

        public static void Record(DamageInstance damage)
        {
            if (damage == null) return;
            double value = damage.LifeDamageValue;
            if (value <= 0 || double.IsNaN(value) || double.IsInfinity(value)) return;

            float now = Time.time;
            Window.Enqueue(new Hit { Time = now, Value = value });
            _windowSum += value;
            TotalDamage += value;
            if (value > BiggestHit) BiggestHit = value;
            _lastHitTime = now;

            int skill = damage.SourceSkillID;
            DamageBySkill.TryGetValue(skill, out double s);
            DamageBySkill[skill] = s + value;

            if (damage.DamageBases != null)
            {
                foreach (DamageInstanceBase b in damage.DamageBases)
                {
                    if (b == null || b.Value <= 0) continue;
                    DamageByType.TryGetValue(b.EDamageTypeDefinition, out double t);
                    DamageByType[b.EDamageTypeDefinition] = t + b.Value;
                }
            }
        }

        /// <summary>Called every frame: trims the window and counts combat time.</summary>
        public static void Tick()
        {
            float now = Time.time;
            if (_lastTick >= 0f && now > _lastTick && now - _lastHitTime <= CombatGrace)
                CombatSeconds += now - _lastTick;
            _lastTick = now;

            float window = Mathf.Max(1f, Plugin.DpsWindowSeconds.Value);
            while (Window.Count > 0 && now - Window.Peek().Time > window)
                _windowSum -= Window.Dequeue().Value;
            if (Window.Count == 0) _windowSum = 0;
        }

        public static double CurrentDps
        {
            get
            {
                if (Window.Count == 0) return 0;
                float window = Mathf.Max(1f, Plugin.DpsWindowSeconds.Value);
                // Use the time actually covered when the fight just started.
                float span = Mathf.Clamp(Time.time - Window.Peek().Time, 1f, window);
                return _windowSum / span;
            }
        }

        public static double AverageDps => CombatSeconds > 0.5f ? TotalDamage / CombatSeconds : 0;

        public static string SkillName(int id)
        {
            if (SkillNames.TryGetValue(id, out string name)) return name;
            name = id == -1 ? "Прочее (эффекты, недуги)" : $"Навык {id}";
            try
            {
                if (id != -1)
                {
                    SkillDefinition def = SkillDefinition.GetSkillDefinition(id);
                    if (def != null)
                    {
                        string key = def.LocalizedName;
                        string localized = string.IsNullOrEmpty(key) ? null : RosettaStone.Interpret(key);
                        name = !string.IsNullOrEmpty(localized) && localized != key ? localized : (def as UnityEngine.Object)?.name ?? name;
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.Log.LogDebug($"Skill name lookup failed for {id}: {e.Message}");
            }
            SkillNames[id] = name;
            return name;
        }

        public static IEnumerable<KeyValuePair<int, double>> TopSkills(int count) =>
            DamageBySkill.OrderByDescending(p => p.Value).Take(count);
    }

    [HarmonyPatch(typeof(EnemyManager), "Handle_EnemyHurt")]
    internal static class EnemyHurtPatch
    {
        private static void Postfix(IEnemy enemy, DamageInstance damage) => DpsMeter.Record(damage);
    }

    [HarmonyPatch(typeof(EnemyManager), "Handle_EnemyDied")]
    internal static class EnemyDiedPatch
    {
        private static void Postfix(IEnemy enemy, DamageInstance damage) => DpsMeter.Record(damage);
    }

    [HarmonyPatch(typeof(ResultsManager), nameof(ResultsManager.StartCollectingData))]
    internal static class RunStartPatch
    {
        private static void Postfix() => DpsMeter.Reset();
    }
}

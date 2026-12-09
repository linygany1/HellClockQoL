using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace HellClockQoL
{
    /// <summary>
    /// Builds HellClockQoL.build.txt from a maxroll.gg Hell Clock planner link
    /// (https://maxroll.gg/hell-clock/planner/&lt;id&gt;), using maxroll's public profile data:
    /// blessing choices and their order, relics (all variants), their affixes, imbues and corruptions.
    /// Banish / avoid lists are not part of the planner data; manual entries are kept when re-importing
    /// the same planner.
    /// </summary>
    internal static class MaxrollImport
    {
        private static readonly Regex IdRx = new Regex(@"(?:maxroll\.gg/hell-clock/planner/)?([A-Za-z0-9]{6,12})(?:[/?#].*)?$");
        private const string SourceMarker = "# source-id: ";

        /// <summary>Status line for the overlay (shown for a few seconds).</summary>
        public static string Status;
        public static float StatusUntil;
        private static bool _running;

        // Utility / farming affixes that say nothing about the build's power.
        private static readonly HashSet<string> NotBuildAffixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ExperienceGainAffix", "GoldGainAffix", "RelicDropChanceAffix", "CurrencyDropChanceAffix",
        };

        public static string ParseId(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            text = text.Trim();
            if (text.Contains("maxroll") && !text.Contains("hell-clock/planner/")) return null;
            Match m = IdRx.Match(text);
            return m.Success ? m.Groups[1].Value : null;
        }

        public static string CurrentSourceId()
        {
            try
            {
                if (!File.Exists(BuildProfile.FilePath)) return null;
                foreach (string l in File.ReadAllLines(BuildProfile.FilePath, Encoding.UTF8))
                {
                    if (l.StartsWith(SourceMarker)) return l.Substring(SourceMarker.Length).Trim();
                    if (l.Contains("(maxroll fr6lfu0x)")) return "fr6lfu0x"; // the bundled default profile
                }
            }
            catch { }
            return null;
        }

        public static void Start(MonoBehaviour host, string linkOrId)
        {
            string id = ParseId(linkOrId);
            if (id == null)
            {
                Show("<color=#FF9A6A>Импорт билда: в буфере обмена нет ссылки maxroll.gg/hell-clock/planner/…</color>");
                return;
            }
            if (_running) return;
            host.StartCoroutine(Run(id));
        }

        private static void Show(string s, float seconds = 8f)
        {
            Status = s;
            StatusUntil = Time.unscaledTime + seconds;
            Plugin.Log.LogInfo("[Build import] " + Regex.Replace(s, "<[^>]+>", ""));
        }

        private static IEnumerator Run(string id)
        {
            _running = true;
            Show($"Импорт билда {id}…", 30f);
            using (var req = new UnityWebRequest("https://planners.maxroll.gg/profiles/hell-clock/" + id, "GET"))
            {
                req.downloadHandler = new DownloadHandlerBuffer();
                req.timeout = 20;
                yield return req.SendWebRequest();
                try
                {
                    if (req.result != UnityWebRequest.Result.Success)
                    {
                        Show($"<color=#FF6A6A>Импорт билда не удался: {req.error} (код {req.responseCode})</color>");
                        yield break;
                    }
                    string text = Build(id, req.downloadHandler.text, out string summary);
                    if (File.Exists(BuildProfile.FilePath))
                        File.Copy(BuildProfile.FilePath, BuildProfile.FilePath + ".bak", true);
                    File.WriteAllText(BuildProfile.FilePath, text, Encoding.UTF8);
                    BuildProfile.Load();
                    Show($"<color=#9BE37A>Билд импортирован:</color> {summary}", 10f);
                }
                catch (Exception e)
                {
                    Show($"<color=#FF6A6A>Импорт билда не удался: {e.Message}</color>");
                    Plugin.Log.LogWarning($"Build import failed: {e}");
                }
                finally { _running = false; }
            }
            _running = false;
        }

        private static string Build(string id, string json, out string summary)
        {
            JObject root = JObject.Parse(json);
            string name = ((string)root["name"] ?? id).Replace("|", "/").Replace("#", "").Trim();
            JToken data = root["data"];
            if (data != null && data.Type == JTokenType.String) data = JObject.Parse((string)data);
            JToken build = data?["planner"]?["builds"]?.FirstOrDefault();
            if (build == null) throw new Exception("в профиле нет билда");

            var sb = new StringBuilder();
            sb.AppendLine("# Профиль билда для Hell Clock QoL — импортирован с maxroll.gg (клавиша импорта читает ссылку из буфера обмена).");
            sb.AppendLine("# Можно править вручную. При повторном импорте того же планировщика [banish] и [avoid] сохраняются.");
            sb.AppendLine(SourceMarker + id);
            sb.AppendLine();
            sb.AppendLine("[name]");
            sb.AppendLine(name);
            sb.AppendLine();

            // ---- blessings: every chosen blessing, in the planner's order, one group per skill / foundation ----
            int prio = 0;
            sb.AppendLine("[priority]");
            JToken bl = build["blessings"];
            void Group(string title, IEnumerable<JToken> groups)
            {
                foreach (JToken g in groups ?? Enumerable.Empty<JToken>())
                {
                    var ids = new List<string>();
                    string gid = (string)g["id"];
                    // Skill groups are keyed by the skill; foundation / divine groups by their first blessing.
                    if (title != "skill" && !string.IsNullOrEmpty(gid)) ids.Add(gid);
                    foreach (JToken o in g["options"] ?? new JArray()) if (o.Type == JTokenType.String) ids.Add((string)o);
                    if (ids.Count == 0) continue;
                    sb.AppendLine("# " + (title == "skill" ? gid : title));
                    foreach (string b in ids) { sb.AppendLine(b); prio++; }
                }
            }
            Group("Божественное", bl?["divine"]);
            Group("skill", bl?["skills"]);
            Group("Основы", bl?["common"]);
            sb.AppendLine();

            // ---- manual sections kept from the previous import of the same planner ----
            string keepBanish = "", keepAvoid = "";
            if (CurrentSourceId() == id) { keepBanish = Section("banish"); keepAvoid = Section("avoid"); }
            sb.AppendLine("[banish]");
            sb.AppendLine("# Изгнание в планировщике не хранится. Формат: ID благословения | пояснение");
            sb.Append(keepBanish);
            sb.AppendLine();
            sb.AppendLine("[avoid]");
            sb.Append(keepAvoid);
            sb.AppendLine();

            // ---- relics: union over all variants (progression steps) ----
            var uniques = new List<string>();
            var good = new List<string>();
            var imbue = new Dictionary<string, List<string>>();
            var corrupt = new List<string>();
            void AddTo(List<string> l, string v) { if (!string.IsNullOrEmpty(v) && !l.Contains(v)) l.Add(v); }

            // Unique relics from every variant (progression steps); affixes, imbues and corruptions only from the
            // variant selected in the planner (other variants are often leveling / alternative setups).
            var variants = (build["relics"]?["variants"] as JArray) ?? new JArray();
            int active = (int?)build["relics"]?["active"] ?? variants.Count - 1;
            if (active < 0 || active >= variants.Count) active = variants.Count - 1;
            string variantName = active >= 0 ? (string)variants[active]["name"] : null;
            for (int vi = 0; vi < variants.Count; vi++)
                foreach (JToken r in variants[vi]["data"] ?? new JArray())
                {
                    if (r == null || r.Type != JTokenType.Object) continue;
                    string rid = (string)r["id"];
                    if (string.IsNullOrEmpty(rid)) continue;
                    if (!Regex.IsMatch(rid, @"^(Small|Large|Grand|Exalted)Relic_", RegexOptions.IgnoreCase)) AddTo(uniques, rid);
                    if (vi != active) continue;
                    AddTo(good, (string)r["special"]);
                    foreach (JToken a in r["affixes"] ?? new JArray())
                        if (a.Type == JTokenType.String && !NotBuildAffixes.Contains((string)a)) AddTo(good, (string)a);
                    string size = SizeOf(rid);
                    if (!imbue.TryGetValue(size, out var list)) imbue[size] = list = new List<string>();
                    AddTo(list, (string)r["imbued"]);
                    AddTo(corrupt, (string)r["corrupted"]);
                }

            sb.AppendLine("[relics]");
            foreach (string u in uniques) sb.AppendLine(u);
            sb.AppendLine();
            sb.AppendLine("[relic affixes]");
            foreach (string g in good) sb.AppendLine(g);
            sb.AppendLine();
            sb.AppendLine("[relic useless]");
            sb.AppendLine("# Формат: ID модификатора | пояснение (заполняется вручную)");
            sb.AppendLine();
            foreach (var kv in imbue.OrderBy(k => k.Key))
            {
                sb.AppendLine(kv.Key.Length == 0 ? "[imbue]" : "[imbue " + kv.Key + "]");
                foreach (string i in kv.Value) sb.AppendLine(i);
                sb.AppendLine();
            }
            sb.AppendLine("[corrupt]");
            foreach (string c in corrupt) sb.AppendLine(c);

            if (variantName != null) sb.Insert(sb.ToString().IndexOf("[relic affixes]") + "[relic affixes]".Length + Environment.NewLine.Length, $"# вариант реликвий из планировщика: {variantName}{Environment.NewLine}");
            summary = $"{name} — благословений {prio}, ключевых реликвий {uniques.Count}, модификаторов {good.Count}";
            return sb.ToString();
        }

        private static string SizeOf(string relicId)
        {
            foreach (string s in new[] { "Exalted", "Grand", "Large", "Small" })
                if (relicId.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0) return s;
            return "";
        }

        /// <summary>Raw lines of a section of the current profile file (without the header).</summary>
        private static string Section(string name)
        {
            try
            {
                var sb = new StringBuilder();
                bool inside = false;
                foreach (string raw in File.ReadAllLines(BuildProfile.FilePath, Encoding.UTF8))
                {
                    string l = raw.Trim();
                    if (l.StartsWith("[") && l.EndsWith("]")) { inside = l.Substring(1, l.Length - 2).Trim().Equals(name, StringComparison.OrdinalIgnoreCase); continue; }
                    if (inside && l.Length > 0 && !l.StartsWith("#")) sb.AppendLine(raw);
                }
                return sb.ToString();
            }
            catch { return ""; }
        }
    }
}

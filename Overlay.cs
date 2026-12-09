using System;
using System.Collections.Generic;
using System.Linq;
using HellClock.Blessings;
using HellClock.Chests;
using HellClock.RelicInventory;
using UnityEngine;

namespace HellClockQoL
{
    /// <summary>Draws the DPS meter, chest markers and blessing DPS labels with IMGUI.</summary>
    internal class Overlay : MonoBehaviour
    {
        private GUIStyle _box, _label, _small, _center, _wrapMain, _wrapNote, _wrapLeft;
        private Texture2D _arrow, _panel, _panelDark;
        private float _scale = 1f;
        private float _nextCleanup;

        private void Start()
        {
            string id = MaxrollImport.ParseId(Plugin.MaxrollUrl.Value);
            if (id != null && id != MaxrollImport.CurrentSourceId()) MaxrollImport.Start(this, id);
        }

        private void Update()
        {
            DpsMeter.Tick();
            if (Time.unscaledTime >= _nextCleanup)
            {
                _nextCleanup = Time.unscaledTime + 1f;
                ChestMarkers.Cleanup();
                foreach (var dead in BlessingDps.Labels.Keys.Where(c => c == null).ToList())
                    BlessingDps.Labels.Remove(dead);
                foreach (var dead in BlessingDps.BuildTags.Keys.Where(c => c == null).ToList())
                    BlessingDps.BuildTags.Remove(dead);
                foreach (var dead in RelicDps.Labels.Keys.Where(c => c == null).ToList())
                    RelicDps.Labels.Remove(dead);
                foreach (var dead in RelicDps.Tags.Keys.Where(c => c == null).ToList())
                    RelicDps.Tags.Remove(dead);
            }
        }

        private void OnGUI()
        {
            HandleKeys();
            if (Event.current.type != EventType.Repaint) return;
            EnsureStyles();

            if (MaxrollImport.Status != null && Time.unscaledTime < MaxrollImport.StatusUntil)
            {
                var c = new GUIContent(MaxrollImport.Status);
                float w = Mathf.Min(Screen.width - Px(40), _wrapMain.CalcSize(c).x + Px(40));
                float h = _wrapMain.CalcHeight(c, w - Px(20)) + Px(12);
                var r = new Rect((Screen.width - w) / 2, Px(80), w, h);
                GUI.DrawTexture(r, _panelDark);
                GUI.Label(new Rect(r.x + Px(10), r.y + Px(6), w - Px(20), h - Px(12)), c, _wrapMain);
            }

            try
            {
                var player = ClassSingleton<PlayerManager>.Instance?.PlayerController;
                if (player == null || !player.isActiveAndEnabled) return;

                if (Plugin.ChestMarkersEnabled.Value) DrawChests(player.transform.position);
                if (Plugin.DpsMeterEnabled.Value) DrawDpsMeter();
                DrawBlessingLabels();
                DrawRelicLabels();
                if (Plugin.ImbuePoolsEnabled.Value) DrawImbuePools();
            }
            catch (Exception e)
            {
                Plugin.Log.LogWarning($"Overlay error: {e}");
            }
        }

        private void HandleKeys()
        {
            Event e = Event.current;
            if (e.type != EventType.KeyDown) return;
            if (e.keyCode == Plugin.BuildImportKey.Value) { MaxrollImport.Start(this, GUIUtility.systemCopyBuffer); return; }
            if (e.keyCode == Plugin.DpsMeterToggleKey.Value) Plugin.DpsMeterEnabled.Value = !Plugin.DpsMeterEnabled.Value;
            else if (e.keyCode == Plugin.DpsMeterResetKey.Value) DpsMeter.Reset();
            else if (e.keyCode == Plugin.ChestMarkersToggleKey.Value) Plugin.ChestMarkersEnabled.Value = !Plugin.ChestMarkersEnabled.Value;
            else if (e.keyCode == Plugin.ImbueShowAllKey.Value) Plugin.ImbueShowAll.Value = !Plugin.ImbueShowAll.Value;
        }

        // ---------- DPS meter ----------

        private void DrawDpsMeter()
        {
            var lines = new List<string>
            {
                $"<b>DPS</b>  <color=#FFD36A><b>{Fmt(DpsMeter.CurrentDps)}</b></color>   сред. {Fmt(DpsMeter.AverageDps)}",
                $"<size={Px(12)}>всего {Fmt(DpsMeter.TotalDamage)} · в бою {DpsMeter.CombatSeconds:0}с · макс. удар {Fmt(DpsMeter.BiggestHit)}</size>",
            };

            double total = DpsMeter.TotalDamage;
            foreach (var p in DpsMeter.TopSkills(Mathf.Max(0, Plugin.DpsTopSkills.Value)))
            {
                double share = total > 0 ? p.Value / total * 100 : 0;
                double dps = DpsMeter.CombatSeconds > 0.5f ? p.Value / DpsMeter.CombatSeconds : 0;
                lines.Add($"<size={Px(12)}>{Trim(DpsMeter.SkillName(p.Key), 22)}  <color=#C8C8C8>{share:0}% · {Fmt(dps)}/с</color></size>");
            }

            string text = string.Join("\n", lines);
            Vector2 pos = Plugin.DpsMeterPosition.Value * _scale;
            Vector2 size = _label.CalcSize(new GUIContent(text));
            var rect = new Rect(pos.x, pos.y, Mathf.Max(size.x, Px(220)) + Px(16), size.y + Px(10));
            GUI.DrawTexture(rect, _panel);
            GUI.Label(new Rect(rect.x + Px(8), rect.y + Px(5), rect.width - Px(16), rect.height), text, _label);
        }

        // ---------- Chests ----------

        private void DrawChests(Vector3 playerPos)
        {
            Camera cam = Camera.main;
            if (cam == null || ChestMarkers.Unopened.Count == 0) return;

            float maxDist = Plugin.ChestMaxDistance.Value;
            float margin = Px(40);
            var screenRect = new Rect(margin, margin, Screen.width - margin * 2, Screen.height - margin * 2);
            var center = new Vector2(Screen.width / 2f, Screen.height / 2f);

            foreach (ChestInteractable chest in ChestMarkers.Unopened)
            {
                if (chest == null || !chest.isActiveAndEnabled || !chest.CanBeInteractedWith) continue;
                Vector3 world = chest.transform.position;
                float dist = Vector3.Distance(new Vector3(world.x, 0, world.z), new Vector3(playerPos.x, 0, playerPos.z));
                if (maxDist > 0 && dist > maxDist) continue;

                Vector3 sp = cam.WorldToScreenPoint(world + Vector3.up * 1.2f);
                var gp = new Vector2(sp.x, Screen.height - sp.y);
                bool behind = sp.z < 0;
                string label = $"Сундук {dist:0} м";

                if (!behind && screenRect.Contains(gp))
                {
                    var r = CenteredRect(gp, label);
                    GUI.DrawTexture(r, _panel);
                    GUI.Label(r, label, _center);
                    continue;
                }

                // Off-screen: arrow on the screen edge pointing towards the chest.
                Vector2 dir = gp - center;
                if (behind) dir = -dir;
                if (dir.sqrMagnitude < 0.01f) dir = Vector2.up;
                dir.Normalize();
                float t = Mathf.Min(
                    Mathf.Abs((dir.x >= 0 ? screenRect.xMax - center.x : center.x - screenRect.xMin) / (Mathf.Abs(dir.x) + 1e-5f)),
                    Mathf.Abs((dir.y >= 0 ? screenRect.yMax - center.y : center.y - screenRect.yMin) / (Mathf.Abs(dir.y) + 1e-5f)));
                Vector2 edge = center + dir * t;

                float angle = Mathf.Atan2(dir.y, dir.x) * 57.29578f;
                float a = Px(26);
                Matrix4x4 saved = GUI.matrix;
                GUIUtility.RotateAroundPivot(angle, edge);
                GUI.DrawTexture(new Rect(edge.x - a / 2, edge.y - a / 2, a, a), _arrow);
                GUI.matrix = saved;

                var lr = CenteredRect(edge - dir * Px(34), $"{dist:0} м");
                GUI.DrawTexture(lr, _panel);
                GUI.Label(lr, $"{dist:0} м", _center);
            }
        }

        private Rect CenteredRect(Vector2 p, string text)
        {
            Vector2 s = _center.CalcSize(new GUIContent(text));
            s += new Vector2(Px(10), Px(4));
            return new Rect(p.x - s.x / 2, p.y - s.y / 2, s.x, s.y);
        }

        // ---------- Blessing cards ----------

        private void DrawBlessingLabels()
        {
            var cards = new HashSet<BlessingCard>(BlessingDps.Labels.Keys);
            cards.UnionWith(BlessingDps.BuildTags.Keys);
            foreach (BlessingCard card in cards)
            {
                if (card == null || !card.isActiveAndEnabled || card.IsBanished) continue;
                RectTransform rt = card.Container != null ? card.Container : card.transform as RectTransform;
                float used = 0;
                if (Plugin.BlessingDpsEnabled.Value && BlessingDps.Labels.TryGetValue(card, out string dps))
                    used = DrawAbove(card, rt, dps, 0);
                if (BlessingDps.BuildTags.TryGetValue(card, out string tag))
                    DrawAbove(card, rt, tag, used);
            }
        }

        private void DrawRelicLabels()
        {
            var tips = new HashSet<RelicTooltipInfo>(RelicDps.Labels.Keys);
            tips.UnionWith(RelicDps.Tags.Keys);
            foreach (RelicTooltipInfo tip in tips)
            {
                if (tip == null || !tip.isActiveAndEnabled) continue;
                var rt = tip.transform as RectTransform;
                float used = 0;
                if (Plugin.RelicDpsEnabled.Value && RelicDps.Labels.TryGetValue(tip, out string dps))
                    used = DrawAbove(tip, rt, dps, 0);
                if (RelicDps.Tags.TryGetValue(tip, out string tag))
                    DrawAbove(tip, rt, tag, used);
            }
        }

        // ---------- Imbue / corruption pools ----------

        private void DrawImbuePools()
        {
            RelicTooltip tooltip = RelicTooltip.Instance;
            bool tooltipShown = tooltip != null && tooltip.IsShowing && ImbuePools.LastTooltip != null && ImbuePools.LastTooltip.isActiveAndEnabled;
            Rect? anchor = tooltipShown ? ScreenRect(ImbuePools.LastTooltip, ImbuePools.LastTooltip.transform as RectTransform) : null;
            if (anchor == null)
            {
                Vector2 m = Event.current.mousePosition;
                anchor = new Rect(m.x + Px(24), m.y, 0, 0);
            }

            var currency = ImbuePools.ActiveCurrency();
            if (currency != null)
            {
                bool hovering = ImbuePools.HoveredSlot != null;
                if (!tooltipShown && !hovering) return;
                string text = ImbuePools.LastRelic == null
                    ? "<color=#B8B8B8>Наведите на реликвию: набор модификаторов зависит от её размера и тира</color>"
                    : ImbuePools.TextFor(ImbuePools.LastRelic, currency);
                if (text != null) DrawColumns(anchor.Value, new List<string> { text }, Px(480));
                return;
            }

            if (Plugin.ImbueShowAll.Value && tooltipShown && ImbuePools.LastRelic != null)
                DrawColumns(anchor.Value, ImbuePools.AllImbueTexts(ImbuePools.LastRelic), Px(360));
        }

        /// <summary>Panels side by side to the right of the anchor (or to the left if they don't fit).</summary>
        private void DrawColumns(Rect anchor, List<string> texts, float colWidth)
        {
            if (texts.Count == 0) return;
            float pad = Px(8), gap = Px(6);
            float total = texts.Count * colWidth + (texts.Count - 1) * gap;
            float x = anchor.xMax + gap;
            if (x + total > Screen.width) x = anchor.xMin - gap - total;
            if (x < 0) x = Mathf.Max(0, Screen.width - total);

            foreach (string t in texts)
            {
                var content = new GUIContent(t);
                float h = _wrapLeft.CalcHeight(content, colWidth - pad * 2) + pad * 2;
                float y = Mathf.Clamp(anchor.yMin, 0, Mathf.Max(0, Screen.height - h));
                var r = new Rect(x, y, colWidth, h);
                GUI.DrawTexture(r, _panelDark);
                GUI.Label(new Rect(r.x + pad, r.y + pad, r.width - pad * 2, r.height - pad * 2), content, _wrapLeft);
                x += colWidth + gap;
            }
        }

        private static Rect? ScreenRect(Component owner, RectTransform rt)
        {
            if (rt == null) return null;
            Canvas canvas = owner.GetComponentInParent<Canvas>();
            if (canvas == null) return null;
            canvas = canvas.rootCanvas;
            Camera cam = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            var corners = new Vector3[4];
            rt.GetWorldCorners(corners);
            Vector2 bl = RectTransformUtility.WorldToScreenPoint(cam, corners[0]);
            Vector2 tr = RectTransformUtility.WorldToScreenPoint(cam, corners[2]);
            return Rect.MinMaxRect(bl.x, Screen.height - tr.y, tr.x, Screen.height - bl.y);
        }

        /// <summary>Draws a label centred just above a UI element.</summary>
        private GUIStyle _measureMain, _measureNote;
        private static readonly System.Text.RegularExpressions.Regex TagRx = new System.Text.RegularExpressions.Regex("<[^>]+>");
        private static string StripTags(string t) => TagRx.Replace(t ?? "", "");

        private float DrawAbove(Component owner, RectTransform rt, string text, float offset = 0)
        {
            if (rt == null) return 0;
            Canvas canvas = owner.GetComponentInParent<Canvas>();
            if (canvas == null) return 0;
            canvas = canvas.rootCanvas;
            Camera cam = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;

            var corners = new Vector3[4];
            rt.GetWorldCorners(corners); // 0 BL, 1 TL, 2 TR, 3 BR
            Vector2 tl = RectTransformUtility.WorldToScreenPoint(cam, corners[1]);
            Vector2 tr = RectTransformUtility.WorldToScreenPoint(cam, corners[2]);
            var top = new Vector2((tl.x + tr.x) / 2f, Screen.height - tl.y);

            // Never wider than the element itself, so neighbouring cards don't overlap.
            float maxWidth = Mathf.Max(Px(80), Mathf.Abs(tr.x - tl.x) - Px(4));
            int nl = text.IndexOf('\n');
            string main = nl >= 0 ? text.Substring(0, nl) : text;
            string note = nl >= 0 ? text.Substring(nl + 1) : null;

            // Measure with tags stripped and a bold font: IMGUI's rich-text measuring ignores <b>, so the box came
            // out narrower than the drawn text, which then wrapped and spilled over the next label.
            float pad = Px(6);
            var mMain = new GUIContent(StripTags(main));
            var mNote = note == null ? null : new GUIContent(StripTags(note));
            float w = Mathf.Min(maxWidth, Mathf.Max(_measureMain.CalcSize(mMain).x,
                                                     mNote == null ? 0 : _measureNote.CalcSize(mNote).x) + pad * 2 + Px(6));
            float inner = w - pad * 2;
            float hMain = Mathf.Max(_measureMain.CalcHeight(mMain, inner), _wrapMain.CalcHeight(new GUIContent(main), inner));
            float hNote = mNote == null ? 0 : Mathf.Max(_measureNote.CalcHeight(mNote, inner), _wrapNote.CalcHeight(new GUIContent(note), inner));
            float h = hMain + hNote + Px(6);

            // Above the element; if there is no room (tooltip near the top of the screen), stack below it
            // instead of clamping onto the element's own text.
            float y = top.y - h - Px(6) - offset;
            if (y < 0)
            {
                Vector2 bl = RectTransformUtility.WorldToScreenPoint(cam, corners[0]);
                y = Screen.height - bl.y + Px(6) + offset;
            }
            float x = Mathf.Clamp(top.x - w / 2, 0, Mathf.Max(0, Screen.width - w));
            var r = new Rect(x, y, w, h);
            GUI.DrawTexture(r, _panel);
            GUI.Label(new Rect(r.x + pad, r.y + Px(2), inner, hMain), main, _wrapMain);
            if (note != null) GUI.Label(new Rect(r.x + pad, r.y + Px(2) + hMain, inner, hNote), note, _wrapNote);
            return offset + h + Px(4);
        }

        // ---------- helpers ----------

        private void EnsureStyles()
        {
            float scale = Mathf.Max(0.75f, Screen.height / 1080f);
            if (_box != null && Mathf.Approximately(scale, _scale)) return;
            _scale = scale;

            _panel = _panel ?? MakeTex(new Color(0f, 0f, 0f, 0.6f));
            _panelDark = _panelDark ?? MakeTex(new Color(0.05f, 0.04f, 0.04f, 0.92f));
            _arrow = _arrow ?? MakeArrow(new Color(1f, 0.82f, 0.3f, 0.95f));

            _box = new GUIStyle(GUI.skin.box);
            _label = new GUIStyle(GUI.skin.label) { richText = true, fontSize = Px(15), wordWrap = false };
            _label.normal.textColor = Color.white;
            _small = new GUIStyle(_label) { fontSize = Px(12) };
            _center = new GUIStyle(_label) { alignment = TextAnchor.MiddleCenter, fontSize = Px(14) };
            _wrapMain = new GUIStyle(_center) { wordWrap = true, fontSize = Px(14) };
            _wrapNote = new GUIStyle(_center) { wordWrap = true, fontSize = Px(11) };
            _measureMain = new GUIStyle(_wrapMain) { richText = false, fontStyle = FontStyle.Bold };
            _measureNote = new GUIStyle(_wrapNote) { richText = false, fontStyle = FontStyle.Bold };
            _center.normal.textColor = new Color(1f, 0.9f, 0.55f);
            _wrapLeft = new GUIStyle(_label) { wordWrap = true, fontSize = Px(13), alignment = TextAnchor.UpperLeft };
        }

        private int Px(float v) => Mathf.RoundToInt(v * _scale);

        private static string Trim(string s, int max) => s.Length <= max ? s : s.Substring(0, max - 1) + "…";

        private static string Fmt(double v)
        {
            if (v >= 1e9) return (v / 1e9).ToString("0.00") + "B";
            if (v >= 1e6) return (v / 1e6).ToString("0.00") + "M";
            if (v >= 1e4) return (v / 1e3).ToString("0.0") + "K";
            return v.ToString("0");
        }

        private static Texture2D MakeTex(Color c)
        {
            var t = new Texture2D(1, 1) { hideFlags = HideFlags.HideAndDontSave };
            t.SetPixel(0, 0, c);
            t.Apply();
            return t;
        }

        /// <summary>A solid triangle pointing right (+x).</summary>
        private static Texture2D MakeArrow(Color c)
        {
            const int n = 32;
            var t = new Texture2D(n, n, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear };
            var clear = new Color(0, 0, 0, 0);
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float half = (n - 1 - x) / 2f; // triangle half-height shrinks towards the tip
                    bool inside = Mathf.Abs(y - (n - 1) / 2f) <= half;
                    t.SetPixel(x, y, inside ? c : clear);
                }
            t.Apply();
            return t;
        }
    }
}

using System;
using System.Collections.Generic;
using UnityEngine;

namespace NOMADD.WSO
{
    public struct AnchorEntry
    {
        public string Id;
        public string DisplayName;
        public string UniqueName;
        public GlobalPosition Position;
        public Airbase Airbase;
    }

    public class AirfieldAnchorService : MonoBehaviour
    {
        private readonly List<AnchorEntry> _anchors = new List<AnchorEntry>(32);
        private readonly Dictionary<string, AnchorEntry> _byId = new Dictionary<string, AnchorEntry>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _idByUniqueName = new Dictionary<string, string>(StringComparer.Ordinal);
        private float _lastRebuildTime = -10f;

        public IReadOnlyList<AnchorEntry> Anchors => _anchors;

        public void Initialize()
        {
            RebuildAnchors();
        }

        public void RebuildAnchors()
        {
            _anchors.Clear();
            _byId.Clear();
            _idByUniqueName.Clear();

            try
            {
                var list = new List<Airbase>();
                foreach (var kvp in FactionRegistry.airbaseLookup)
                {
                    Airbase ab = kvp.Value;
                    if (ab == null || ab.AttachedAirbase || ab.center == null) continue;
                    string uName = ab.SavedAirbase != null && !string.IsNullOrEmpty(ab.SavedAirbase.UniqueName)
                        ? ab.SavedAirbase.UniqueName
                        : kvp.Key;
                    if (string.IsNullOrEmpty(uName)) continue;
                    if (uName.StartsWith("<UNIT_AIRBASE>++", StringComparison.Ordinal)) continue;
                    list.Add(ab);
                }

                list.Sort((a, b) =>
                {
                    string na = a.SavedAirbase?.UniqueName ?? string.Empty;
                    string nb = b.SavedAirbase?.UniqueName ?? string.Empty;
                    return string.CompareOrdinal(na, nb);
                });

                int idx = 1;
                for (int i = 0; i < list.Count; i++)
                {
                    Airbase ab = list[i];
                    string uName = ab.SavedAirbase?.UniqueName ?? $"AF_{idx:00}";
                    if (_idByUniqueName.ContainsKey(uName)) continue;

                    string id = $"AF:{idx:00}";
                    string disp = ab.SavedAirbase?.DisplayName;
                    if (string.IsNullOrWhiteSpace(disp)) disp = uName;

                    AnchorEntry entry = new AnchorEntry
                    {
                        Id = id,
                        DisplayName = disp,
                        UniqueName = uName,
                        Position = ab.center.GlobalPosition(),
                        Airbase = ab
                    };

                    _anchors.Add(entry);
                    _byId[id] = entry;
                    _idByUniqueName[uName] = id;
                    idx++;
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[Anchors] Rebuild failed: {ex.Message}");
            }

            _lastRebuildTime = Time.unscaledTime;
        }

        public void EnsureFresh()
        {
            if (_anchors.Count == 0 || Time.unscaledTime - _lastRebuildTime > 15f)
            {
                RebuildAnchors();
            }
        }

        public bool TryGetById(string id, out AnchorEntry entry)
        {
            EnsureFresh();
            return _byId.TryGetValue(id ?? string.Empty, out entry);
        }

        public AnchorEntry ResolveReferenceAnchor(GlobalPosition fromPos, string pinnedId)
        {
            EnsureFresh();
            if (!string.IsNullOrEmpty(pinnedId) && _byId.TryGetValue(pinnedId, out AnchorEntry pinned))
            {
                return pinned;
            }
            return FindNearestAnchor(fromPos);
        }

        public AnchorEntry FindNearestAnchor(GlobalPosition fromPos)
        {
            EnsureFresh();
            if (_anchors.Count == 0)
            {
                return new AnchorEntry { Id = "AF:00", DisplayName = "BULLSEYE", UniqueName = "BULLSEYE", Position = default };
            }

            AnchorEntry best = _anchors[0];
            float bestDistSq = float.MaxValue;
            for (int i = 0; i < _anchors.Count; i++)
            {
                AnchorEntry e = _anchors[i];
                float dx = e.Position.x - fromPos.x;
                float dz = e.Position.z - fromPos.z;
                float dSq = dx * dx + dz * dz;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    best = e;
                }
            }
            return best;
        }

        public string CyclePinnedAirfield(GlobalPosition fromPos, string currentPinnedId)
        {
            EnsureFresh();
            if (_anchors.Count == 0) return string.Empty;

            if (string.IsNullOrEmpty(currentPinnedId))
            {
                return _anchors[0].Id;
            }

            for (int i = 0; i < _anchors.Count; i++)
            {
                if (_anchors[i].Id == currentPinnedId)
                {
                    if (i + 1 < _anchors.Count) return _anchors[i + 1].Id;
                    return string.Empty; // back to AUTO nearest
                }
            }
            return string.Empty;
        }

        public static int BearingDeg(GlobalPosition from, GlobalPosition to)
        {
            float dx = to.x - from.x;
            float dz = to.z - from.z;
            float deg = Mathf.Atan2(dx, dz) * Mathf.Rad2Deg;
            if (deg < 0f) deg += 360f;
            return Mathf.RoundToInt(deg) % 360;
        }

        public static float DistanceMeters(GlobalPosition from, GlobalPosition to)
        {
            float dx = to.x - from.x;
            float dy = to.y - from.y;
            float dz = to.z - from.z;
            return Mathf.Sqrt(dx * dx + dy * dy + dz * dz);
        }

        public static float SignedBearingDeg(Aircraft ac, GlobalPosition targetPos)
        {
            if (ac == null) return 0f;
            GlobalPosition self = ac.GlobalPosition();
            Vector3 toTarget = new Vector3(targetPos.x - self.x, 0f, targetPos.z - self.z);
            if (toTarget.sqrMagnitude < 0.01f) return 0f;
            toTarget.Normalize();

            Vector3 fwd = ac.transform.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 0.01f) fwd = Vector3.forward;
            fwd.Normalize();

            return Vector3.SignedAngle(fwd, toTarget, Vector3.up);
        }

        public static int ClockFromAircraft(Aircraft ac, GlobalPosition targetPos)
        {
            float signedAngle = SignedBearingDeg(ac, targetPos);
            if (signedAngle < 0f) signedAngle += 360f;
            int clock = Mathf.RoundToInt(signedAngle / 30f) % 12;
            return clock == 0 ? 12 : clock;
        }

        public static string NotchDirection(Aircraft ac, GlobalPosition targetPos)
        {
            float bearing = SignedBearingDeg(ac, targetPos);
            float toRightBeam = Mathf.DeltaAngle(bearing, 90f);
            float toLeftBeam = Mathf.DeltaAngle(bearing, -90f);
            float absRight = Mathf.Abs(toRightBeam);
            float absLeft = Mathf.Abs(toLeftBeam);

            float chosen = absRight <= absLeft ? toRightBeam : toLeftBeam;
            if (Mathf.Abs(absRight - absLeft) < 0.5f)
            {
                chosen = toRightBeam;
            }

            // Positive delta means relative bearing must increase, which is a left turn.
            return chosen >= 0f ? "left" : "right";
        }

        public static string BreakDirectionFromClock(int clock)
        {
            if (clock >= 1 && clock <= 5) return "left";
            if (clock >= 7 && clock <= 11) return "right";
            return "left";
        }

        public static string ElevationToken(Aircraft ac, GlobalPosition targetPos)
        {
            if (ac == null) return "level";
            float diff = targetPos.y - ac.GlobalPosition().y;
            if (diff > 600f) return "high";
            if (diff < -600f) return "low";
            return "level";
        }

        public static int HeadingDeg(Unit u)
        {
            if (u == null) return 0;
            Vector3 fwd = u.transform.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 0.01f) return 0;
            float deg = Mathf.Atan2(fwd.x, fwd.z) * Mathf.Rad2Deg;
            if (deg < 0f) deg += 360f;
            return Mathf.RoundToInt(deg) % 360;
        }

        public static int MagneticBearingFromAircraft(Aircraft ac, GlobalPosition targetPos)
        {
            if (ac == null) return 0;
            return BearingDeg(ac.GlobalPosition(), targetPos);
        }

        public static GlobalPosition OffsetByBearing(GlobalPosition from, int bearingDeg, float meters)
        {
            float rad = bearingDeg * Mathf.Deg2Rad;
            return new GlobalPosition(from.x + Mathf.Sin(rad) * meters, from.y, from.z + Mathf.Cos(rad) * meters);
        }

        public static string GridLabel(GlobalPosition pos)
        {
            try
            {
                DynamicMap map = SceneSingleton<DynamicMap>.i;
                if (map != null && map.gridLabels != null)
                {
                    string grid = map.gridLabels.GetGridPosition(pos);
                    if (!string.IsNullOrEmpty(grid)) return grid;
                }
            }
            catch { }
            return string.Empty;
        }

        public static string NormalizeAfId(string token)
        {
            if (string.IsNullOrEmpty(token)) return token;
            string id = token;
            while (id.StartsWith("AF:AF:", StringComparison.Ordinal))
            {
                id = id.Substring(3);
            }
            if (!id.StartsWith("AF:", StringComparison.Ordinal))
            {
                id = "AF:" + id;
            }
            return id;
        }
    }

    internal static class BraaFormat
    {
        public const float NmToMeters = 1f / 0.000539957f;
        public const float BraaRingMeters = 45f * NmToMeters;
        public const float MergeRangeMeters = NmToMeters;
        public const float GroupRangeMeters = NmToMeters;

        public static bool IsMetric =>
            PlayerSettings.unitSystem == PlayerSettings.UnitSystem.Metric;

        public static string RangeUnitLabel => IsMetric ? "km" : "nm";

        public static float RangeUnitsToMeters(int units)
        {
            if (units <= 0) return 0f;
            return IsMetric ? units * 1000f : units * NmToMeters;
        }

        public static float RangeValue(float meters)
        {
            if (IsMetric) return Mathf.Round(meters / 100f) / 10f;
            return Mathf.Round(meters * 0.000539957f);
        }

        public static string RangeShort(float meters)
        {
            float v = RangeValue(meters);
            return IsMetric ? $"{v:0.0}km" : $"{v:0}nm";
        }

        public static string RangeSpeech(float meters)
        {
            float v = RangeValue(meters);
            if (IsMetric) return $"{v:0.0} kilometers";
            return v == 1f ? "1 nautical mile" : $"{v:0} nautical miles";
        }

        public static string AltShort(float meters)
        {
            float m = Mathf.Max(0f, meters);
            if (IsMetric)
            {
                int tens = Mathf.RoundToInt(m / 10f) * 10;
                return $"{tens}m";
            }

            float feet = m * 3.28084f;
            if (feet < 1000f)
            {
                int cherubs = Mathf.RoundToInt(feet / 100f);
                return $"C{cherubs}";
            }

            int angels = Mathf.RoundToInt(feet / 1000f);
            return $"A{angels}";
        }

        public static string AltSpeech(float meters)
        {
            float m = Mathf.Max(0f, meters);
            if (IsMetric)
            {
                int tens = Mathf.RoundToInt(m / 10f) * 10;
                return $"{tens} meters";
            }

            float feet = m * 3.28084f;
            if (feet < 1000f)
            {
                int cherubs = Mathf.RoundToInt(feet / 100f);
                return $"cherubs {cherubs}";
            }

            int angels = Mathf.RoundToInt(feet / 1000f);
            return $"angels {angels}";
        }

        public static string TrackCardinal(int headingDeg)
        {
            int h = ((headingDeg % 360) + 360) % 360;
            string[] names = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };
            int idx = Mathf.RoundToInt(h / 45f) % 8;
            return names[idx];
        }

        public static string TrackSpeech(int headingDeg)
        {
            switch (TrackCardinal(headingDeg))
            {
                case "N": return "north";
                case "NE": return "northeast";
                case "E": return "east";
                case "SE": return "southeast";
                case "S": return "south";
                case "SW": return "southwest";
                case "W": return "west";
                default: return "northwest";
            }
        }

        public static string AspectWord(Aircraft self, Unit bandit)
        {
            if (self == null || bandit == null) return "flank";
            Vector3 toSelf = new Vector3(
                self.GlobalPosition().x - bandit.GlobalPosition().x,
                0f,
                self.GlobalPosition().z - bandit.GlobalPosition().z);
            if (toSelf.sqrMagnitude < 0.01f) return "hot";
            Vector3 fwd = bandit.transform.forward;
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 0.01f) return "flank";
            float ang = Vector3.Angle(fwd, toSelf);
            if (ang <= 60f) return "hot";
            if (ang >= 120f) return "cold";
            return "flank";
        }

        public static string SelfBraaSpeech(Aircraft ac, Unit target, string label, bool includeAlt, bool includeAspect)
        {
            if (ac == null || target == null) return label;
            GlobalPosition self = ac.GlobalPosition();
            GlobalPosition pos = target.GlobalPosition();
            float meters = AirfieldAnchorService.DistanceMeters(self, pos);
            var sb = new System.Text.StringBuilder(96);
            sb.Append(label).Append(", ");
            if (meters > BraaRingMeters)
            {
                int brg = AirfieldAnchorService.MagneticBearingFromAircraft(ac, pos);
                sb.Append("BRAA ").Append(brg.ToString("000"));
            }
            else
            {
                int clock = AirfieldAnchorService.ClockFromAircraft(ac, pos);
                sb.Append(clock).Append(" o'clock");
            }
            sb.Append(", ").Append(RangeSpeech(meters));
            if (includeAlt)
            {
                sb.Append(", ").Append(AltSpeech(pos.y));
            }
            if (includeAspect)
            {
                sb.Append(", ").Append(AspectWord(ac, target));
            }
            sb.Append('.');
            return sb.ToString();
        }

        public static string SelfBraaSpeechAt(Aircraft ac, GlobalPosition pos, int headingDeg, string label, bool includeAlt, bool includeAspect)
        {
            if (ac == null) return label;
            GlobalPosition self = ac.GlobalPosition();
            float meters = AirfieldAnchorService.DistanceMeters(self, pos);
            var sb = new System.Text.StringBuilder(96);
            sb.Append(label).Append(", ");
            if (meters > BraaRingMeters)
            {
                int brg = AirfieldAnchorService.MagneticBearingFromAircraft(ac, pos);
                sb.Append("BRAA ").Append(brg.ToString("000"));
            }
            else
            {
                int clock = AirfieldAnchorService.ClockFromAircraft(ac, pos);
                sb.Append(clock).Append(" o'clock");
            }
            sb.Append(", ").Append(RangeSpeech(meters));
            if (includeAlt) sb.Append(", ").Append(AltSpeech(pos.y));
            if (includeAspect)
            {
                sb.Append(", ").Append(AspectFromHeading(ac, pos, headingDeg));
            }
            sb.Append('.');
            return sb.ToString();
        }

        public static string AspectFromHeading(Aircraft self, GlobalPosition banditPos, int headingDeg)
        {
            if (self == null) return "flank";
            Vector3 toSelf = new Vector3(
                self.GlobalPosition().x - banditPos.x,
                0f,
                self.GlobalPosition().z - banditPos.z);
            if (toSelf.sqrMagnitude < 0.01f) return "hot";
            float rad = headingDeg * Mathf.Deg2Rad;
            Vector3 fwd = new Vector3(Mathf.Sin(rad), 0f, Mathf.Cos(rad));
            float ang = Vector3.Angle(fwd, toSelf);
            if (ang <= 60f) return "hot";
            if (ang >= 120f) return "cold";
            return "flank";
        }

        public static string AbbreviateAirfield(string displayName)
        {
            if (string.IsNullOrWhiteSpace(displayName)) return "AF";
            string name = displayName.Trim();
            if (name.StartsWith("Airport", StringComparison.OrdinalIgnoreCase) && name.IndexOf(' ') < 0)
            {
                return "APT" + name.Substring("Airport".Length);
            }

            string[] words = name.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 1)
            {
                string w = words[0];
                int digit = -1;
                for (int i = 0; i < w.Length; i++)
                {
                    if (char.IsDigit(w[i])) { digit = i; break; }
                }
                if (digit > 0) return char.ToUpperInvariant(w[0]) + w.Substring(digit);
                return w.Length <= 4 ? w.ToUpperInvariant() : char.ToUpperInvariant(w[0]).ToString();
            }

            var sb = new System.Text.StringBuilder(12);
            for (int i = 0; i < words.Length; i++)
            {
                string w = words[i];
                if (w.Equals("Airport", StringComparison.OrdinalIgnoreCase))
                {
                    sb.Append("APT");
                    continue;
                }
                if (i > 0 && IsGridToken(w))
                {
                    sb.Append(w.ToUpperInvariant());
                    continue;
                }
                sb.Append(char.ToUpperInvariant(w[0]));
            }
            return sb.ToString();
        }

        private static bool IsGridToken(string word)
        {
            if (string.IsNullOrEmpty(word) || word.Length < 2 || word.Length > 4) return false;
            if (!char.IsLetter(word[0])) return false;
            for (int i = 1; i < word.Length; i++)
            {
                if (!char.IsDigit(word[i])) return false;
            }
            return true;
        }

        public static float HalfUnitRounded(float meters)
        {
            if (IsMetric)
            {
                float km = meters * 0.001f;
                return Mathf.Round(km * 2f) / 2f;
            }
            float nm = meters * 0.000539957f;
            return Mathf.Round(nm * 2f) / 2f;
        }

        public static string HalfUnitSpeech(float meters)
        {
            float v = HalfUnitRounded(meters);
            string unit = IsMetric ? "kilometers" : "nautical miles";
            if (Mathf.Abs(v - 0.5f) < 0.01f) return "half a " + (IsMetric ? "kilometer" : "nautical mile");
            if (Mathf.Abs(v - 1f) < 0.01f) return "one " + (IsMetric ? "kilometer" : "nautical mile");
            if (Mathf.Abs(v - Mathf.Round(v)) < 0.01f) return $"{v:0} {unit}";
            int whole = Mathf.FloorToInt(v);
            return whole <= 0 ? $"half a {(IsMetric ? "kilometer" : "nautical mile")}" : $"{whole} and a half {unit}";
        }

        public static string HalfUnitShort(float meters)
        {
            float v = HalfUnitRounded(meters);
            return Mathf.Abs(v - Mathf.Round(v)) < 0.01f ? $"{v:0}" : $"{v:0.0}";
        }

        public static string SpeedShort(float metersPerSec)
        {
            if (IsMetric) return $"{metersPerSec * 3.6f:0}km/h";
            return $"{metersPerSec * 1.94384f:0}kt";
        }

        public static string PictureSpeech(string label, AnchorEntry af, int brg, float meters, float altMeters, bool includeAlt)
        {
            string name = !string.IsNullOrEmpty(af.DisplayName) ? af.DisplayName : af.Id;
            if (includeAlt)
            {
                return $"{label}, {name}, {brg:000}, {RangeSpeech(meters)}, {AltSpeech(altMeters)}.";
            }
            return $"{label}, {name}, {brg:000}, {RangeSpeech(meters)}.";
        }
    }
}

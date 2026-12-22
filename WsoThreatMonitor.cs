using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using HarmonyLib;
using NuclearOption;
using NuclearOption.SavedMission;
using UnityEngine;

namespace NOMADD.WSO
{
    public class WsoThreatMonitor : MonoBehaviour
    {
        private WsoSettings _settings;
        private AirfieldAnchorService _anchors;
        private WsoVoiceEngine _voice;
        private WsoCommsProtocol _comms;

        private Aircraft _boundAircraft;
        private MissileWarning _boundWarning;
        private FactionHQ _boundHq;
        private readonly HashSet<uint> _announcedMissileIds = new HashSet<uint>();
        private readonly HashSet<uint> _knownHqIds = new HashSet<uint>();
        private readonly Dictionary<string, float> _cooldowns = new Dictionary<string, float>(64, StringComparer.Ordinal);

        private bool _wasSpikedFighter;
        private bool _wasSpikedSam;
        private bool _wasSpikedShip;
        private float _spikeClearTimer;
        private float _lastSpikeTxTime;
        private float _lastMergeTxTime;
        private float _lastJamDryCallTime;
        private float _lastRadarJammedCallTime;
        private float _lastDamageCallTime;
        private float _lastGearCallTime;
        private bool _bingoCalled;
        private bool _fuelCriticalCalled;
        private bool _flaresLowCalled;
        private bool _flaresOutCalled;
        private bool _winchesterCalled;
        private float _nextScanTime;
        private bool _ejectLoopActive;
        private float _nextEjectSpeakTime;
        private readonly List<Aircraft> _airScratch = new List<Aircraft>(16);
        private readonly List<Aircraft> _groupScratch = new List<Aircraft>(8);

        public void Initialize(WsoSettings settings, AirfieldAnchorService anchors, WsoVoiceEngine voice, WsoCommsProtocol comms)
        {
            _settings = settings;
            _anchors = anchors;
            _voice = voice;
            _comms = comms;
        }

        public void OnMissileLaunched(Missile missile)
        {
            if (missile == null || _settings == null || !_settings.MasterEnabled || !_settings.SurvivalEnabled) return;
            if (!GameManager.GetLocalAircraft(out Aircraft ac) || ac == null || ac.disabled) return;
            if (missile.targetID != ac.persistentID) return;

            AnnounceIncomingMissile(ac, missile);
        }

        public void OnLaserIlluminatingAircraft(Aircraft target, Unit emitter)
        {
            if (target == null || _settings == null || !_settings.MasterEnabled || !_settings.SurvivalEnabled) return;
            if (!GameManager.GetLocalAircraft(out Aircraft ac) || target != ac) return;
            if (!IsOffCooldown("p1_laser", 3.0f)) return;

            int clock = emitter != null ? AirfieldAnchorService.ClockFromAircraft(ac, emitter.GlobalPosition()) : 12;
            string line = $"Laser on us, {clock} o'clock! Break line of sight!";
            _voice.Enqueue(WsoPriority.P1_Critical, line, 4f, true);
            _comms.ReportHud($"LASER {clock:00} O'CLOCK - BREAK LOS", 4.5f);
        }

        public void OnNuclearShockwave(Shockwave wave, GlobalPosition origin, float yieldKilotons)
        {
            if (_settings == null || !_settings.MasterEnabled || !_settings.SurvivalEnabled) return;
            if (!GameManager.GetLocalAircraft(out Aircraft ac) || ac == null || ac.disabled) return;

            GlobalPosition self = ac.GlobalPosition();
            float dist = AirfieldAnchorService.DistanceMeters(self, origin);
            if (dist > 60000f) return;

            int clock = AirfieldAnchorService.ClockFromAircraft(ac, origin);
            float etaSec = dist / 340f;
            string line = etaSec > 2f
                ? $"Nuke blast, {clock} o'clock! Turn cold, brace!"
                : "Inbound nuke! Turn cold!";

            _voice.Enqueue(WsoPriority.P1_Critical, line, 5f, true);
            _comms.ReportHud($"NUKE BLAST {clock:00} O'CLOCK (ETA {etaSec:F0}s)", 6f);

            AnchorEntry af = _anchors.ResolveReferenceAnchor(self, _settings.PinnedAirfieldId);
            int brg = AirfieldAnchorService.BearingDeg(af.Position, origin);
            string wire = string.Format(CultureInfo.InvariantCulture,
                "[WSO1] NUK|{0}|B:{1:000}|R:{2:F1}|A:{3:F0}",
                af.Id, brg, dist * 0.001f, Mathf.Max(0f, origin.y));
            _comms.BroadcastWire(WsoPriority.P1_Critical, "NUK", wire);
        }

        public void OnAircraftDamaged(Aircraft ac, DamageInfo info)
        {
            if (ac == null || _settings == null || !_settings.MasterEnabled || !_settings.SystemsEnabled) return;
            if (!GameManager.GetLocalAircraft(out Aircraft local) || ac != local) return;
            if (!IsOffCooldown("sys_dmg", 3.0f)) return;

            string grade = AssessDamageGrade(ac);
            if (grade == "catastrophic")
            {
                StartEjectLoop();
            }
            else
            {
                string call = grade == "low" ? "Damage low." :
                    grade == "medium" ? "Damage medium." : "Damage significant.";
                _voice.Enqueue(grade == "significant" ? WsoPriority.P1_Critical : WsoPriority.P2_High, call, 4f, true);
                _comms.ReportHud(("DAMAGE " + grade).ToUpperInvariant(), 4f);
            }

            if (_settings.SortieChatEnabled && Time.unscaledTime - _lastDamageCallTime > 12f)
            {
                _lastDamageCallTime = Time.unscaledTime;
                GlobalPosition self = ac.GlobalPosition();
                AnchorEntry af = _anchors.ResolveReferenceAnchor(self, _settings.PinnedAirfieldId);
                int brg = AirfieldAnchorService.BearingDeg(af.Position, self);
                float rngKm = AirfieldAnchorService.DistanceMeters(af.Position, self) * 0.001f;
                string tag = ac.HasEjected() ? "EJT" : "DMG";
                string wire = string.Format(CultureInfo.InvariantCulture,
                    "[WSO1] DEF|{0}|{1}|B:{2:000}|R:{3:F1}",
                    tag, af.Id, brg, rngKm);
                _comms.BroadcastWire(WsoPriority.P1_Critical, "DEF|DMG", wire);
            }
        }

        public void OnFuelTankChanged(Unit unit, bool ruptured, bool onFire)
        {
            if (unit == null || _settings == null || !_settings.MasterEnabled || !_settings.SystemsEnabled) return;
            if (!GameManager.GetLocalAircraft(out Aircraft local) || unit != local) return;
            if (!IsOffCooldown("sys_fuel_tank", 5f)) return;

            string msg = onFire ? "Fuel fire!" : (ruptured ? "Fuel leak!" : null);
            if (msg != null)
            {
                _voice.Enqueue(WsoPriority.P2_High, msg, 4f, true);
                _comms.ReportHud(msg.ToUpperInvariant(), 4f);
            }
        }

        public void TriggerPictureCalloutNow()
        {
            if (!GameManager.GetLocalAircraft(out Aircraft ac) || ac == null || ac.disabled) return;
            if (!GameManager.GetLocalHQ(out FactionHQ hq) || hq == null) return;

            GlobalPosition self = ac.GlobalPosition();
            float bestDistSq = float.MaxValue;
            Unit nearestBandit = null;

            foreach (var kvp in hq.trackingDatabase)
            {
                TrackingInfo ti = kvp.Value;
                if (ti == null || !ti.Observed() || !ti.TryGetUnit(out Unit u) || u == null || u.disabled) continue;
                if (u.NetworkHQ == null || u.NetworkHQ == hq) continue;
                if (!(u is Aircraft)) continue;

                GlobalPosition p = ti.GetPosition();
                float dSq = FastMath.SquareDistance(self, p);
                if (!_settings.IsInsidePictureRange(Mathf.Sqrt(dSq))) continue;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    nearestBandit = u;
                }
            }

            if (nearestBandit == null)
            {
                _voice.Enqueue(WsoPriority.P3_Medium, "Picture clean.", 3f, true);
                _comms.ReportHud("PICTURE CLEAN", 3f);
                return;
            }

            CollectHostileAircraft(hq, self, _airScratch);
            BuildGroup((Aircraft)nearestBandit, _airScratch, _groupScratch);
            AnnounceAirGroup(ac, _groupScratch, true);
        }

        private void Update()
        {
            if (_settings == null || !_settings.MasterEnabled) return;

            if (!GameManager.GetLocalAircraft(out Aircraft ac) || ac == null || ac.disabled)
            {
                StopEjectLoop();
                UnbindAircraft();
                return;
            }

            if (ac.HasEjected())
            {
                StopEjectLoop();
            }

            if (_boundAircraft != ac)
            {
                BindAircraft(ac);
            }

            TickEjectLoop(ac);

            if (Time.unscaledTime < _nextScanTime) return;
            _nextScanTime = Time.unscaledTime + 0.25f;

            CheckHazardsAndSystems(ac);
            CheckMergeAndSpikes(ac);
            CheckFuelAndAmmo(ac);
        }

        private void BindAircraft(Aircraft ac)
        {
            UnbindAircraft();
            _boundAircraft = ac;
            _announcedMissileIds.Clear();
            _knownHqIds.Clear();
            _bingoCalled = false;
            _fuelCriticalCalled = false;
            _flaresLowCalled = false;
            _flaresOutCalled = false;
            _winchesterCalled = false;

            ac.onRadarWarning += OnRadarWarning;
            ac.onJam += OnAircraftJammed;

            _boundWarning = ac.GetMissileWarningSystem();
            if (_boundWarning != null)
            {
                _boundWarning.onMissileWarning += OnMissileWarning;
                _boundWarning.offMissileWarning += OnOffMissileWarning;
            }

            if (GameManager.GetLocalHQ(out FactionHQ hq) && hq != null)
            {
                _boundHq = hq;
                foreach (var key in hq.trackingDatabase.Keys)
                {
                    _knownHqIds.Add(key.Id);
                }
                hq.onDiscoverUnit += OnHqDiscoverUnit;
                hq.onExclusionZone += OnExclusionZoneFromHq;
            }
        }

        private void UnbindAircraft()
        {
            if (_boundAircraft != null)
            {
                _boundAircraft.onRadarWarning -= OnRadarWarning;
                _boundAircraft.onJam -= OnAircraftJammed;
                _boundAircraft = null;
            }
            if (_boundWarning != null)
            {
                _boundWarning.onMissileWarning -= OnMissileWarning;
                _boundWarning.offMissileWarning -= OnOffMissileWarning;
                _boundWarning = null;
            }
            if (_boundHq != null)
            {
                _boundHq.onDiscoverUnit -= OnHqDiscoverUnit;
                _boundHq.onExclusionZone -= OnExclusionZoneFromHq;
                _boundHq = null;
            }
        }

        private void OnMissileWarning(MissileWarning.OnMissileWarning e)
        {
            if (e.missile == null || _boundAircraft == null || !_settings.SurvivalEnabled) return;
            AnnounceIncomingMissile(_boundAircraft, e.missile);
        }

        private void OnOffMissileWarning(MissileWarning.OffMissileWarning e)
        {
            if (e.missile == null || _boundAircraft == null || !_settings.SurvivalEnabled) return;
            _announcedMissileIds.Remove(e.missile.persistentID.Id);
            if (_boundWarning != null && _boundWarning.knownMissiles.Count == 0 && IsOffCooldown("p1_defeated", 2.0f))
            {
                _voice.Enqueue(WsoPriority.P2_High, "Missile defeated.", 3f, true);
            }
        }

        private void AnnounceIncomingMissile(Aircraft ac, Missile m)
        {
            uint id = m.persistentID.Id;
            if (!_announcedMissileIds.Add(id)) return;

            int clock = AirfieldAnchorService.ClockFromAircraft(ac, m.GlobalPosition());
            string dir = AirfieldAnchorService.NotchDirection(ac, m.GlobalPosition());
            string seeker = string.Empty;
            try { seeker = m.GetSeekerType() ?? string.Empty; } catch { }
            bool radarMissile = seeker.Equals("ARH", StringComparison.OrdinalIgnoreCase) ||
                                seeker.Equals("SARH", StringComparison.OrdinalIgnoreCase);

            int activeCount = _boundWarning != null ? _boundWarning.knownMissiles.Count : 1;
            string line;
            if (activeCount >= 2)
            {
                line = radarMissile
                    ? $"Multiple missiles! Nearest {clock} o'clock, notch {dir}!"
                    : $"Multiple missiles! Nearest {clock} o'clock, break {dir}!";
            }
            else if (seeker.Equals("IR", StringComparison.OrdinalIgnoreCase))
            {
                line = $"Missile, {clock} o'clock! Break {dir}, flare!";
            }
            else if (radarMissile)
            {
                line = $"Radar missile, {clock} o'clock! Notch {dir}, music!";
            }
            else
            {
                line = $"Missile, {clock} o'clock! Break {dir}, defend!";
            }

            if (IsOffCooldown($"msl_clk_{clock}", 2.0f))
            {
                _voice.Enqueue(WsoPriority.P1_Critical, line, 4f, true);
                string verb = radarMissile ? "NOTCH" : "BREAK";
                _comms.ReportHud($"MISSILE {clock:00} O'CLOCK - {verb} {dir.ToUpperInvariant()}", 4.5f);
            }

            if (Time.unscaledTime - _lastSpikeTxTime > 6f)
            {
                _lastSpikeTxTime = Time.unscaledTime;
                GlobalPosition self = ac.GlobalPosition();
                AnchorEntry af = _anchors.ResolveReferenceAnchor(self, _settings.PinnedAirfieldId);
                int brg = AirfieldAnchorService.BearingDeg(af.Position, self);
                float rngKm = AirfieldAnchorService.DistanceMeters(af.Position, self) * 0.001f;
                string wire = string.Format(CultureInfo.InvariantCulture,
                    "[WSO1] DEF|MSL|{0}|B:{1:000}|R:{2:F1}|A:{3:F0}",
                    af.Id, brg, rngKm, Mathf.Max(0f, self.y));
                _comms.BroadcastWire(WsoPriority.P1_Critical, "DEF|MSL", wire);
            }
        }

        private void OnRadarWarning(Aircraft.OnRadarWarning e)
        {
            if (_boundAircraft == null || !_settings.RwrEnabled) return;
            if (!e.detected || e.emitter == null) return;

            int clock = AirfieldAnchorService.ClockFromAircraft(_boundAircraft, e.emitter.GlobalPosition());
            if (e.emitter is Aircraft)
            {
                if (!_wasSpikedFighter && IsOffCooldown("rwr_fighter", 6f))
                {
                    _wasSpikedFighter = true;
                    _voice.Enqueue(WsoPriority.P2_High, $"Spiked, fighter, {clock} o'clock!", 4f, true);
                    _comms.ReportHud($"SPIKED FIGHTER {clock:00} O'CLOCK", 3.5f);
                }
            }
            else if (e.isTarget && e.emitter is Ship)
            {
                if (!_wasSpikedShip && IsOffCooldown("rwr_ship", 6f))
                {
                    _wasSpikedShip = true;
                    _voice.Enqueue(WsoPriority.P2_High, $"Ship lock, {clock} o'clock!", 4f, true);
                    _comms.ReportHud($"SHIP LOCK {clock:00} O'CLOCK", 3.5f);
                }
            }
            else if (e.isTarget && IsOffCooldown("rwr_sam", 6f))
            {
                _wasSpikedSam = true;
                _voice.Enqueue(WsoPriority.P2_High, $"SAM lock, {clock} o'clock! Get low!", 4f, true);
                _comms.ReportHud($"SAM LOCK {clock:00} O'CLOCK", 3.5f);
            }
        }

        private void OnAircraftJammed(Unit.JamEventArgs e)
        {
            if (_boundAircraft == null || !_settings.RwrEnabled) return;
            if (Time.unscaledTime - _lastRadarJammedCallTime < 12f) return;
            _lastRadarJammedCallTime = Time.unscaledTime;

            int clock = e.jammingUnit != null
                ? AirfieldAnchorService.ClockFromAircraft(_boundAircraft, e.jammingUnit.GlobalPosition())
                : 12;
            _voice.Enqueue(WsoPriority.P3_Medium, $"Radar jammed, {clock} o'clock.", 4f, true);
        }

        private void OnExclusionZoneFromHq(ExclusionZone zoneObj)
        {
            if (_boundAircraft == null || !_settings.SurvivalEnabled) return;
            if (!IsOffCooldown("nuke_launch", 5f)) return;

            GlobalPosition pos = zoneObj.position;

            int clock = AirfieldAnchorService.ClockFromAircraft(_boundAircraft, pos);
            _voice.Enqueue(WsoPriority.P1_Critical, "Inbound nuke! Turn cold!", 5f, true);
            _comms.ReportHud($"INBOUND NUKE {clock:00} O'CLOCK", 5f);
        }

        private void OnHqDiscoverUnit(PersistentID id)
        {
            if (!_knownHqIds.Add(id.Id)) return;
            if (_boundAircraft == null || !_settings.PictureEnabled) return;
            if (!GameManager.GetLocalHQ(out FactionHQ hq) || hq == null) return;
            if (!UnitRegistry.TryGetUnit(id, out Unit u) || u == null || u.disabled) return;
            if (u.NetworkHQ == null || u.NetworkHQ == hq) return;

            GlobalPosition self = _boundAircraft.GlobalPosition();
            GlobalPosition pos = u.GlobalPosition();
            float ownMeters = AirfieldAnchorService.DistanceMeters(self, pos);

            AnchorEntry af = _anchors.ResolveReferenceAnchor(self, _settings.PinnedAirfieldId);
            int brg = AirfieldAnchorService.BearingDeg(af.Position, pos);
            float meters = AirfieldAnchorService.DistanceMeters(af.Position, pos);
            float rngKm = meters * 0.001f;

            if (u is Missile m)
            {
                WeaponInfo wi = m.GetWeaponInfo();
                if (wi != null && wi.nuclear)
                {
                    if (IsOffCooldown("pic_nuke", 5f))
                    {
                        _voice.Enqueue(WsoPriority.P1_Critical, "Inbound nuke! Turn cold!", 5f, true);
                    }
                    return;
                }
                if (!_settings.IsInsidePictureRange(ownMeters)) return;
                if (wi != null && (wi.strategic || wi.overHorizon) && IsOffCooldown("pic_cruise", 10f))
                {
                    _voice.Enqueue(WsoPriority.P2_High, BraaFormat.SelfBraaSpeech(_boundAircraft, u, "Cruise missile", false, false), 5f, true);
                    _comms.BroadcastWire(WsoPriority.P2_High, $"MSL|{af.Id}",
                        string.Format(CultureInfo.InvariantCulture, "[WSO1] MSL|CRU:1|{0}|B:{1:000}|R:{2:F1}", af.Id, brg, rngKm));
                }
                return;
            }

            if (!_settings.IsInsidePictureRange(ownMeters)) return;

            if (u is Aircraft air)
            {
                if (!IsOffCooldown("pic_air", 15f)) return;
                CollectHostileAircraft(hq, self, _airScratch);
                BuildGroup(air, _airScratch, _groupScratch);
                AnnounceAirGroup(_boundAircraft, _groupScratch, true);
            }
            else if (u is Ship)
            {
                if (!IsOffCooldown("pic_ship", 25f)) return;
                AnnounceSurface(_boundAircraft, u, af, brg, meters, rngKm, "Hostile ship", "NAV", "SHP");
            }
            else if (u is GroundVehicle && u.definition != null && u.definition.typeIdentity.radar > 0.25f)
            {
                if (!IsOffCooldown("pic_sam", 20f)) return;
                AnnounceSurface(_boundAircraft, u, af, brg, meters, rngKm, "SAM site", "GND", "SAM");
            }
        }

        private void CheckHazardsAndSystems(Aircraft ac)
        {
            if (!_settings.SurvivalEnabled) return;

            AircraftParameters ap = ac.GetAircraftParameters();
            bool isVtol = ap != null && ap.verticalLanding;
            Vector3 vel = ac.rb != null ? ac.rb.linearVelocity : Vector3.zero;

            if (isVtol && ac.radarAlt < 80f && vel.y < -10f && IsOffCooldown("p1_sink", 3f))
            {
                _voice.Enqueue(WsoPriority.P1_Critical, "Sink rate!", 3f, true);
                _comms.ReportHud("SINK RATE", 3f);
            }

            if (_settings.SystemsEnabled && !ac.gearDeployed && ac.radarAlt > 12f && ac.radarAlt < 220f && ac.speed < 110f && vel.y < -1.5f)
            {
                if (GameManager.GetLocalHQ(out FactionHQ hq) && hq != null && hq.AnyNearAirbase(ac.transform.position, out Airbase nearAf) && nearAf.CurrentHQ == hq)
                {
                    if (Time.unscaledTime - _lastGearCallTime > 12f)
                    {
                        _lastGearCallTime = Time.unscaledTime;
                        _voice.Enqueue(WsoPriority.P3_Medium, "Check gear.", 4f, true);
                        _comms.ReportHud("CHECK GEAR", 4f);
                    }
                }
            }
        }

        private void CheckMergeAndSpikes(Aircraft ac)
        {
            if (_wasSpikedFighter || _wasSpikedSam || _wasSpikedShip)
            {
                _spikeClearTimer += 0.25f;
                if (_spikeClearTimer >= 4f)
                {
                    _wasSpikedFighter = false;
                    _wasSpikedSam = false;
                    _wasSpikedShip = false;
                    _spikeClearTimer = 0f;
                    if (_settings.RwrEnabled && IsOffCooldown("rwr_clear", 4f))
                    {
                        _voice.Enqueue(WsoPriority.P2_High, "Lock broken.", 3f, true);
                    }
                }
            }

            if (!_settings.PictureEnabled) return;
            if (!GameManager.GetLocalHQ(out FactionHQ hq) || hq == null) return;

            GlobalPosition self = ac.GlobalPosition();
            foreach (var kvp in hq.trackingDatabase)
            {
                TrackingInfo ti = kvp.Value;
                if (ti == null || !ti.Observed() || !ti.TryGetUnit(out Unit u) || u == null || u.disabled) continue;
                if (u.NetworkHQ == null || u.NetworkHQ == hq) continue;
                if (!(u is Aircraft)) continue;

                GlobalPosition p = ti.GetPosition();
                float dist = AirfieldAnchorService.DistanceMeters(self, p);
                if (dist <= BraaFormat.MergeRangeMeters && IsOffCooldown($"mrg_{u.persistentID.Id}", 8f))
                {
                    int clock = AirfieldAnchorService.ClockFromAircraft(ac, p);
                    _voice.Enqueue(WsoPriority.P2_High, $"Merge, {clock} o'clock, {BraaFormat.RangeSpeech(dist)}.", 4f, true);
                    _comms.ReportHud($"MERGE {clock:00} O'CLOCK", 4f);

                    if (Time.unscaledTime - _lastMergeTxTime > 12f)
                    {
                        _lastMergeTxTime = Time.unscaledTime;
                        GlobalPosition mergePt = new GlobalPosition((self.x + p.x) * 0.5f, (self.y + p.y) * 0.5f, (self.z + p.z) * 0.5f);
                        AnchorEntry af = _anchors.ResolveReferenceAnchor(self, _settings.PinnedAirfieldId);
                        int brg = AirfieldAnchorService.BearingDeg(af.Position, mergePt);
                        float rngKm = AirfieldAnchorService.DistanceMeters(af.Position, mergePt) * 0.001f;
                        _comms.BroadcastWire(WsoPriority.P2_High, "DEF|MRG",
                            string.Format(CultureInfo.InvariantCulture, "[WSO1] DEF|MRG|{0}|B:{1:000}|R:{2:F1}|A:{3:F0}",
                                af.Id, brg, rngKm, Mathf.Max(0f, mergePt.y)));
                    }
                    break;
                }
            }

            if (_settings.RwrEnabled && (_wasSpikedFighter || _wasSpikedSam || _wasSpikedShip))
            {
                PowerSupply ps = ac.GetPowerSupply();
                if (ps != null && ps.GetCharge() < 0.05f && Time.unscaledTime - _lastJamDryCallTime > 10f)
                {
                    _lastJamDryCallTime = Time.unscaledTime;
                    _voice.Enqueue(WsoPriority.P2_High, "Jammer dry!", 4f, true);
                    _comms.ReportHud("JAMMER DRY", 4f);
                }
            }
        }

        private void CheckFuelAndAmmo(Aircraft ac)
        {
            if (!_settings.SystemsEnabled) return;

            float fuel = ac.GetFuelLevel();
            float bingo = ac.GetAircraftParameters()?.lowFuelThreshold ?? 0.2f;

            if (!_bingoCalled && fuel <= bingo && fuel > 0.05f)
            {
                _bingoCalled = true;
                _voice.Enqueue(WsoPriority.P2_High, "Bingo fuel.", 4f, true);
                _comms.ReportHud("BINGO FUEL", 4f);
                if (_settings.SortieChatEnabled)
                {
                    AnchorEntry af = _anchors.ResolveReferenceAnchor(ac.GlobalPosition(), _settings.PinnedAirfieldId);
                    _comms.BroadcastWire(WsoPriority.P3_Medium, "STS|BNG", $"[WSO1] STS|BNG|{af.Id}");
                }
            }
            else if (!_fuelCriticalCalled && fuel > 0f && fuel <= 0.05f)
            {
                _fuelCriticalCalled = true;
                _voice.Enqueue(WsoPriority.P1_Critical, "Fuel critical!", 4f, true);
                _comms.ReportHud("FUEL CRITICAL", 4f);
            }

            FlareEjector[] ejectors = ac.GetComponentsInChildren<FlareEjector>(true);
            if (ejectors != null && ejectors.Length > 0)
            {
                int totalFlares = 0;
                int totalMax = 0;
                for (int i = 0; i < ejectors.Length; i++)
                {
                    totalFlares += ejectors[i].GetAmmo();
                    totalMax += ejectors[i].GetMaxAmmo();
                }
                if (totalMax > 0)
                {
                    if (!_flaresOutCalled && totalFlares <= 0)
                    {
                        _flaresOutCalled = true;
                        _voice.Enqueue(WsoPriority.P1_Critical, "Flares out!", 4f, true);
                        _comms.ReportHud("FLARES OUT", 4f);
                    }
                    else if (!_flaresLowCalled && totalFlares > 0 && totalFlares <= 10)
                    {
                        _flaresLowCalled = true;
                        _voice.Enqueue(WsoPriority.P2_High, "Flares low.", 4f, true);
                        _comms.ReportHud("FLARES LOW", 4f);
                    }
                }
            }

            if (!_winchesterCalled && ac.weaponStations != null && ac.weaponStations.Count > 0)
            {
                int guidedOrOrdnance = 0;
                int gunsAmmo = 0;
                for (int i = 0; i < ac.weaponStations.Count; i++)
                {
                    WeaponStation ws = ac.weaponStations[i];
                    if (ws == null || ws.WeaponInfo == null) continue;
                    WeaponInfo wi = ws.WeaponInfo;
                    if (wi.cargo || wi.troops || wi.sling || wi.jato || wi.jammer) continue;
                    if (wi.gun) gunsAmmo += ws.Ammo;
                    else if (wi.missile || wi.bomb || wi.glideBomb) guidedOrOrdnance += ws.Ammo;
                }
                if (guidedOrOrdnance == 0)
                {
                    _winchesterCalled = true;
                    string line = gunsAmmo > 0 ? "Guns only." : "Winchester.";
                    _voice.Enqueue(WsoPriority.P3_Medium, line, 4f, true);
                    _comms.ReportHud(line.ToUpperInvariant(), 4f);
                    if (_settings.SortieChatEnabled)
                    {
                        AnchorEntry af = _anchors.ResolveReferenceAnchor(ac.GlobalPosition(), _settings.PinnedAirfieldId);
                        _comms.BroadcastWire(WsoPriority.P3_Medium, "STS|WIN", $"[WSO1] STS|WIN|{af.Id}");
                    }
                }
            }
        }

        private void CollectHostileAircraft(FactionHQ hq, GlobalPosition self, List<Aircraft> dest)
        {
            dest.Clear();
            if (hq == null) return;
            foreach (var kvp in hq.trackingDatabase)
            {
                TrackingInfo ti = kvp.Value;
                if (ti == null || !ti.Observed() || !ti.TryGetUnit(out Unit u) || u == null || u.disabled) continue;
                if (u.NetworkHQ == null || u.NetworkHQ == hq) continue;
                if (!(u is Aircraft ac)) continue;
                if (!_settings.IsInsidePictureRange(AirfieldAnchorService.DistanceMeters(self, ti.GetPosition()))) continue;
                dest.Add(ac);
            }
        }

        private static void BuildGroup(Aircraft seed, List<Aircraft> pool, List<Aircraft> group)
        {
            group.Clear();
            if (seed == null) return;
            group.Add(seed);
            bool grew = true;
            while (grew)
            {
                grew = false;
                for (int i = 0; i < pool.Count; i++)
                {
                    Aircraft cand = pool[i];
                    if (cand == null || group.Contains(cand)) continue;
                    for (int g = 0; g < group.Count; g++)
                    {
                        if (AirfieldAnchorService.DistanceMeters(cand.GlobalPosition(), group[g].GlobalPosition()) <= BraaFormat.GroupRangeMeters)
                        {
                            group.Add(cand);
                            grew = true;
                            break;
                        }
                    }
                }
            }
        }

        private void AnnounceAirGroup(Aircraft selfAc, List<Aircraft> group, bool transmit)
        {
            if (selfAc == null || group == null || group.Count == 0) return;
            GlobalPosition self = selfAc.GlobalPosition();
            AnchorEntry af = _anchors.ResolveReferenceAnchor(self, _settings.PinnedAirfieldId);

            GlobalPosition center = default;
            float altSum = 0f;
            for (int i = 0; i < group.Count; i++)
            {
                GlobalPosition p = group[i].GlobalPosition();
                center.x += p.x; center.y += p.y; center.z += p.z;
                altSum += p.y;
            }
            center.x /= group.Count; center.y /= group.Count; center.z /= group.Count;

            int bullBrg = AirfieldAnchorService.BearingDeg(af.Position, center);
            float bullM = AirfieldAnchorService.DistanceMeters(af.Position, center);
            float bullKm = bullM * 0.001f;
            int leadTrack = AirfieldAnchorService.HeadingDeg(group[0]);
            bool sameTrack = true;
            for (int i = 1; i < group.Count; i++)
            {
                if (Mathf.Abs(Mathf.DeltaAngle(leadTrack, AirfieldAnchorService.HeadingDeg(group[i]))) > 35f)
                {
                    sameTrack = false;
                    break;
                }
            }

            string speech;
            string hud;
            string wire;
            if (group.Count == 1)
            {
                Aircraft bandit = group[0];
                bool hvt = bandit.definition != null && bandit.definition.typeIdentity.strategic > 0.25f;
                string label = hvt ? "High value air" : "Bandit";
                speech = BraaFormat.SelfBraaSpeech(selfAc, bandit, label, true, true);
                hud = label.ToUpperInvariant();
                int hdg = AirfieldAnchorService.HeadingDeg(bandit);
                wire = string.Format(CultureInfo.InvariantCulture,
                    "[WSO1] AIR|{0}|{1}|B:{2:000}|R:{3:F1}|A:{4:F0}|T:{5:000}",
                    hvt ? "HVT" : "FTR", af.Id, bullBrg, bullKm, Mathf.Max(0f, bandit.GlobalPosition().y), hdg);
            }
            else if (sameTrack)
            {
                MeasureWideDeep(group, leadTrack, out float deepM, out float wideM);
                speech = BraaFormat.SelfBraaSpeechAt(selfAc, center, leadTrack, group.Count + " bandits", true, true);
                speech = speech.TrimEnd('.') + $", tracking {BraaFormat.TrackSpeech(leadTrack)}, {BraaFormat.HalfUnitSpeech(deepM)} deep, {BraaFormat.HalfUnitSpeech(wideM)} wide.";
                hud = group.Count + " BANDITS";
                wire = string.Format(CultureInfo.InvariantCulture,
                    "[WSO1] AIR|GRP:{0}|{1}|B:{2:000}|R:{3:F1}|A:{4:F0}|T:{5:000}|D:{6:F0}|W:{7:F0}",
                    group.Count, af.Id, bullBrg, bullKm, Mathf.Max(0f, altSum / group.Count), leadTrack, deepM, wideM);
            }
            else
            {
                var splitChat = new StringBuilder(48);
                var splitSpeech = new StringBuilder(96);
                for (int i = 0; i < group.Count; i++)
                {
                    string side = CardinalFromCenter(center, group[i].GlobalPosition());
                    int hdg = AirfieldAnchorService.HeadingDeg(group[i]);
                    if (i > 0) { splitChat.Append(' '); splitSpeech.Append(", "); }
                    splitChat.Append(side).Append(" BAN TRK ").Append(BraaFormat.TrackCardinal(hdg));
                    splitSpeech.Append(side.ToLowerInvariant()).Append(" bandit track ").Append(BraaFormat.TrackSpeech(hdg));
                }
                speech = BraaFormat.SelfBraaSpeechAt(selfAc, center, leadTrack, group.Count + " bandits", true, false);
                speech = speech.TrimEnd('.') + ", " + splitSpeech + ".";
                hud = group.Count + " BANDITS";
                wire = string.Format(CultureInfo.InvariantCulture,
                    "[WSO1] AIR|GRP:{0}|{1}|B:{2:000}|R:{3:F1}|A:{4:F0}|X:{5}",
                    group.Count, af.Id, bullBrg, bullKm, Mathf.Max(0f, altSum / group.Count), splitChat);
            }

            _voice.Enqueue(WsoPriority.P3_Medium, speech, 7f, true);
            _comms.ReportHud(hud, 5f);
            if (transmit)
            {
                _comms.BroadcastWire(WsoPriority.P2_High, $"AIR|{af.Id}", wire);
            }
        }

        private static void MeasureWideDeep(List<Aircraft> group, int trackDeg, out float deepM, out float wideM)
        {
            float rad = trackDeg * Mathf.Deg2Rad;
            Vector3 along = new Vector3(Mathf.Sin(rad), 0f, Mathf.Cos(rad));
            Vector3 right = new Vector3(along.z, 0f, -along.x);
            float minA = float.MaxValue, maxA = float.MinValue, minC = float.MaxValue, maxC = float.MinValue;
            GlobalPosition origin = group[0].GlobalPosition();
            for (int i = 0; i < group.Count; i++)
            {
                GlobalPosition p = group[i].GlobalPosition();
                Vector3 d = new Vector3(p.x - origin.x, 0f, p.z - origin.z);
                float a = Vector3.Dot(d, along);
                float c = Vector3.Dot(d, right);
                if (a < minA) minA = a; if (a > maxA) maxA = a;
                if (c < minC) minC = c; if (c > maxC) maxC = c;
            }
            deepM = Mathf.Max(0f, maxA - minA);
            wideM = Mathf.Max(0f, maxC - minC);
        }

        private static string CardinalFromCenter(GlobalPosition center, GlobalPosition pos)
        {
            float dx = pos.x - center.x;
            float dz = pos.z - center.z;
            if (Mathf.Abs(dz) >= Mathf.Abs(dx)) return dz >= 0f ? "N" : "S";
            return dx >= 0f ? "E" : "W";
        }

        private void AnnounceSurface(Aircraft selfAc, Unit u, AnchorEntry af, int brg, float meters, float rngKm, string label, string tag, string extra)
        {
            string speech = BraaFormat.SelfBraaSpeech(selfAc, u, label, false, false);
            _voice.Enqueue(WsoPriority.P3_Medium, speech, 5f, true);
            _comms.ReportHud(label.ToUpperInvariant(), 5f);

            string grid = AirfieldAnchorService.GridLabel(u.GlobalPosition());
            float spd = u.speed;
            int moveBrg = AirfieldAnchorService.HeadingDeg(u);
            var wire = new StringBuilder(96);
            wire.Append("[WSO1] ").Append(tag).Append('|').Append(extra).Append('|').Append(af.Id);
            wire.Append("|B:").Append(brg.ToString("000"));
            wire.Append("|R:").Append(rngKm.ToString("F1", CultureInfo.InvariantCulture));
            if (!string.IsNullOrEmpty(grid)) wire.Append("|G:").Append(grid);
            if (spd > 1.5f)
            {
                wire.Append("|M:").Append(moveBrg.ToString("000"));
                wire.Append("|S:").Append(spd.ToString("F1", CultureInfo.InvariantCulture));
            }
            _comms.BroadcastWire(WsoPriority.P2_High, $"{tag}|{af.Id}", wire.ToString());
        }

        private string AssessDamageGrade(Aircraft ac)
        {
            if (ac == null) return "low";
            if (ac.cockpit != null && ac.cockpit.IsDetached()) return "catastrophic";
            if (ac.rb != null && ac.rb.angularVelocity.magnitude > 2.4f) return "catastrophic";

            float detached = ac.partDamageTracker != null ? ac.partDamageTracker.GetDetachedRatio() : 0f;
            float hpSum = 0f;
            int hpCount = 0;
            bool leak = false;
            List<UnitPart> parts = ac.GetAllParts();
            if (parts != null)
            {
                for (int i = 0; i < parts.Count; i++)
                {
                    UnitPart p = parts[i];
                    if (p == null) continue;
                    hpSum += p.hitPoints;
                    hpCount++;
                }
            }
            float avgHp = hpCount > 0 ? hpSum / hpCount : 100f;
            FuelTank[] tanks = ac.GetComponentsInChildren<FuelTank>(true);
            if (tanks != null)
            {
                for (int i = 0; i < tanks.Length; i++)
                {
                    if (tanks[i] == null) continue;
                    UnitPart tankPart = tanks[i].GetComponent<UnitPart>();
                    if (tankPart != null && tankPart.hitPoints < 70f) leak = true;
                }
            }

            if (detached > 0.18f || avgHp < 55f) return "significant";
            if (leak || detached > 0.06f || avgHp < 80f) return "medium";
            return "low";
        }

        private void StartEjectLoop()
        {
            _ejectLoopActive = true;
            _nextEjectSpeakTime = 0f;
            _comms.SetEjectHud(true);
        }

        private void StopEjectLoop()
        {
            if (!_ejectLoopActive) return;
            _ejectLoopActive = false;
            _comms.SetEjectHud(false);
        }

        private void TickEjectLoop(Aircraft ac)
        {
            if (!_ejectLoopActive) return;
            if (ac == null || ac.HasEjected() || ac.disabled)
            {
                StopEjectLoop();
                return;
            }
            _comms.SetEjectHud(true);
            if (Time.unscaledTime < _nextEjectSpeakTime) return;
            if (_voice != null && _voice.IsSpeakingOwnCockpit) return;
            _voice.Enqueue(WsoPriority.P1_Critical, "Eject, eject, eject.", 3f, true);
            _nextEjectSpeakTime = Time.unscaledTime + 0.2f;
        }

        private bool IsOffCooldown(string key, float seconds)
        {
            float now = Time.unscaledTime;
            if (_cooldowns.TryGetValue(key, out float last) && now - last < seconds)
            {
                return false;
            }
            _cooldowns[key] = now;
            return true;
        }
    }
}

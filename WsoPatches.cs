using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using NuclearOption.Chat;
using NuclearOption.Networking;
using NuclearOption.SceneLoading;
using Rewired;
using Rewired.UI.ControlMapper;
using UnityEngine;

namespace NOMADD.WSO
{
    public static class WsoPatches
    {
        public const string WsoCategoryName = "WSO";
        public const string ActionMasterToggleName = "WSO Master Toggle";

        private static int _wsoCategoryId = -1;
        private static int _masterToggleActionId = -1;
        private static bool _rewiredInjected;

        private static readonly FieldInfo MappingSetsField = AccessTools.Field(typeof(ControlMapper), "_mappingSets");
        private static readonly FieldInfo ActionIdsReadOnlyField = AccessTools.Field(typeof(ControlMapper), "_actionCategoryIdsReadOnly");

        public static void Apply(Harmony harmony)
        {
            if (harmony == null) return;

            TryPatch(harmony, typeof(MainMenuResourceLoader), "CreateRewiredInstance", prefix: nameof(CreateRewiredInstance_Prefix));
            TryPatch(harmony, typeof(ControlMapper), "Initialize", prefix: nameof(ControlMapper_Initialize_Prefix), parameters: Type.EmptyTypes);
            TryPatch(harmony, typeof(VirtualMFD), "SetupButtons", postfix: nameof(VirtualMFD_SetupButtons_Postfix));
            TryPatch(harmony, typeof(AudioMenu), "Start", postfix: nameof(AudioMenu_Start_Postfix));
            TryPatch(harmony, typeof(ChatManager), "TargetReceiveMessage",
                prefix: nameof(TargetReceiveMessage_Prefix),
                postfix: nameof(TargetReceiveMessage_Postfix));
            TryPatch(harmony, typeof(Shockwave), "Start", postfix: nameof(Shockwave_Start_Postfix));
            TryPatch(harmony, typeof(Laser), "FixedUpdate", postfix: nameof(Laser_FixedUpdate_Postfix));
            TryPatch(harmony, typeof(Aircraft), "RpcDamage", postfix: nameof(Aircraft_RpcDamage_Postfix));
            TryPatch(harmony, typeof(Unit), "RpcFuelTankStatus", postfix: nameof(Unit_RpcFuelTankStatus_Postfix));
        }

        private static void TryPatch(
            Harmony harmony,
            Type type,
            string methodName,
            string prefix = null,
            string postfix = null,
            Type[] parameters = null)
        {
            try
            {
                MethodInfo original = parameters != null
                    ? AccessTools.Method(type, methodName, parameters)
                    : AccessTools.Method(type, methodName);
                if (original == null)
                {
                    Plugin.Log?.LogWarning($"[Patches] Missing {type.Name}.{methodName}");
                    return;
                }

                HarmonyMethod pre = prefix != null ? new HarmonyMethod(typeof(WsoPatches), prefix) : null;
                HarmonyMethod post = postfix != null ? new HarmonyMethod(typeof(WsoPatches), postfix) : null;
                harmony.Patch(original, prefix: pre, postfix: post);
                Plugin.Log?.LogInfo($"[Patches] Hooked {type.Name}.{original.Name}");
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[Patches] {type.Name}.{methodName} skipped: {ex.Message}");
            }
        }

        private static void EnsureRewiredActionRegistered(object userData)
        {
            if (userData == null) return;
            try
            {
                Traverse udTrav = Traverse.Create(userData);
                IList cats = udTrav.Field("actionCategories").GetValue<IList>();
                object cat = null;
                if (cats != null)
                {
                    for (int i = 0; i < cats.Count; i++)
                    {
                        object item = cats[i];
                        if (item == null) continue;
                        string name = Traverse.Create(item).Field("name").GetValue<string>()
                                   ?? Traverse.Create(item).Field("_name").GetValue<string>();
                        if (name == WsoCategoryName)
                        {
                            cat = item;
                            _wsoCategoryId = Traverse.Create(item).Field("id").GetValue<int>();
                            break;
                        }
                    }

                    if (cat == null && cats.GetType().IsGenericType)
                    {
                        Type catType = cats.GetType().GetGenericArguments()[0];
                        cat = Activator.CreateInstance(catType, nonPublic: true);
                        int maxId = 0;
                        for (int i = 0; i < cats.Count; i++)
                        {
                            if (cats[i] == null) continue;
                            int id = Traverse.Create(cats[i]).Field("id").GetValue<int>();
                            if (id > maxId) maxId = id;
                        }
                        _wsoCategoryId = maxId + 1;
                        Traverse.Create(cat).Field("_id").SetValue(_wsoCategoryId);
                        Traverse.Create(cat).Field("_name").SetValue(WsoCategoryName);
                        cats.Add(cat);
                    }
                }

                IList actions = udTrav.Field("actions").GetValue<IList>();
                if (actions != null && _wsoCategoryId >= 0)
                {
                    bool found = false;
                    for (int i = 0; i < actions.Count; i++)
                    {
                        object item = actions[i];
                        if (item == null) continue;
                        string name = Traverse.Create(item).Field("name").GetValue<string>()
                                   ?? Traverse.Create(item).Field("_name").GetValue<string>();
                        if (name == ActionMasterToggleName)
                        {
                            _masterToggleActionId = Traverse.Create(item).Field("id").GetValue<int>();
                            found = true;
                            break;
                        }
                    }
                    if (!found && actions.GetType().IsGenericType)
                    {
                        Type actType = actions.GetType().GetGenericArguments()[0];
                        object act = Activator.CreateInstance(actType, nonPublic: true);
                        int maxId = 0;
                        for (int i = 0; i < actions.Count; i++)
                        {
                            if (actions[i] == null) continue;
                            int id = Traverse.Create(actions[i]).Field("id").GetValue<int>();
                            if (id > maxId) maxId = id;
                        }
                        _masterToggleActionId = maxId + 1;
                        Traverse.Create(act).Field("_id").SetValue(_masterToggleActionId);
                        Traverse.Create(act).Field("_name").SetValue(ActionMasterToggleName);
                        Traverse.Create(act).Field("_type").SetValue(0);
                        Traverse.Create(act).Field("_categoryId").SetValue(_wsoCategoryId);
                        Traverse.Create(act).Field("_userAssignable").SetValue(true);
                        actions.Add(act);
                    }
                }

                _rewiredInjected = _wsoCategoryId >= 0 && _masterToggleActionId >= 0;
            }
            catch (Exception ex)
            {
                Plugin.Log?.LogWarning($"[Bindings] WSO Rewired registration skipped: {ex.Message}");
            }
        }

        public static void PollNativeKeybinds()
        {
            if (!_rewiredInjected || !ReInput.isReady) return;
            if (MapWsoUI.IsTypingInInputField) return;
            try
            {
                Rewired.Player p = ReInput.players.GetPlayer(0);
                if (p != null && _masterToggleActionId >= 0 && p.GetButtonDown(_masterToggleActionId))
                {
                    Plugin.Instance?.Settings?.ToggleMaster();
                    bool on = Plugin.Instance?.Settings?.MasterEnabled ?? true;
                    Plugin.Instance?.Comms?.ReportHud(on ? "MASTER ON" : "MASTER OFF", 3f);
                }
            }
            catch { }
        }

        private static void CreateRewiredInstance_Prefix(UnityEngine.Object prefabObj)
        {
            GameObject prefab = prefabObj as GameObject;
            if (prefab == null) return;
            Type imType = AccessTools.TypeByName("Rewired.InputManager");
            if (imType == null) return;
            Component mgr = prefab.GetComponentInChildren(imType, true);
            if (mgr != null)
            {
                object userData = Traverse.Create(mgr).Field("userData").GetValue();
                EnsureRewiredActionRegistered(userData);
            }
        }

        private static void ControlMapper_Initialize_Prefix(ControlMapper __instance)
        {
            if (_wsoCategoryId < 0) return;
            try
            {
                var sets = MappingSetsField?.GetValue(__instance) as IList;
                if (sets != null)
                {
                    for (int i = 0; i < sets.Count; i++)
                    {
                        var catIds = Traverse.Create(sets[i]).Field("_actionCategoryIds").GetValue<List<int>>();
                        if (catIds != null && !catIds.Contains(_wsoCategoryId))
                        {
                            catIds.Add(_wsoCategoryId);
                        }
                    }
                }
                ActionIdsReadOnlyField?.SetValue(__instance, null);
            }
            catch { }
        }

        private static void VirtualMFD_SetupButtons_Postfix(VirtualMFD __instance)
        {
            Plugin.Instance?.MapUI?.RegisterWithVirtualMfd(__instance);
        }

        private static void AudioMenu_Start_Postfix(AudioMenu __instance)
        {
            Plugin.Instance?.AudioSync?.AttachToAudioMenu(__instance);
        }

        private static void TargetReceiveMessage_Prefix(ref string message, NuclearOption.Networking.Player player, ref bool __state)
        {
            __state = PlayerSettings.chatTts;
            WsoCommsProtocol comms = Plugin.Instance?.Comms;
            if (comms == null) return;

            string sender = player != null ? player.GetDisplayName(PlayerNameContext.ChatOrLeaderboard) : "ALLY";
            bool isOwn = player != null && GameManager.IsLocalPlayer(player);
            if (!comms.TryHandleIncomingChat(sender, message, isOwn, out string localized, out bool suppressTts))
            {
                return;
            }

            message = localized;
            if (suppressTts)
            {
                PlayerSettings.chatTts = false;
            }
        }

        private static void TargetReceiveMessage_Postfix(bool __state)
        {
            PlayerSettings.chatTts = __state;
        }

        private static void Shockwave_Start_Postfix(Shockwave __instance)
        {
            float yieldKt = Traverse.Create(__instance).Field("yieldKilotons").GetValue<float>();
            if (yieldKt >= 0.2f)
            {
                Plugin.Instance?.Monitor?.OnNuclearShockwave(__instance, __instance.transform.GlobalPosition(), yieldKt);
            }
        }

        private static void Laser_FixedUpdate_Postfix(Laser __instance)
        {
            Renderer beam = Traverse.Create(__instance).Field("beamRenderer").GetValue<Renderer>();
            if (beam == null || !beam.enabled) return;

            Unit target = Traverse.Create(__instance).Field("currentTarget").GetValue<Unit>();
            if (target is Aircraft ac)
            {
                Unit attached = Traverse.Create(__instance).Field("attachedUnit").GetValue<Unit>();
                Plugin.Instance?.Monitor?.OnLaserIlluminatingAircraft(ac, attached);
            }
        }

        private static void Aircraft_RpcDamage_Postfix(Aircraft __instance, DamageInfo damageInfo)
        {
            Plugin.Instance?.Monitor?.OnAircraftDamaged(__instance, damageInfo);
        }

        private static void Unit_RpcFuelTankStatus_Postfix(Unit __instance, bool ruptured, bool onFire)
        {
            Plugin.Instance?.Monitor?.OnFuelTankChanged(__instance, ruptured, onFire);
        }
    }
}

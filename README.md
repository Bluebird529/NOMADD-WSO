Full transparency this was made with the use of AI

NOMADD WSO is a BepInEx plugin for Nuclear Option that hooks into the game at launch using Harmony to add a client-side weapons systems officer without replacing the game's core flight or combat systems. It watches aircraft telemetry, threats, and systems, speaks callouts with Windows TTS, mirrors short alerts on the HUD, and can send compact allied team-chat reports. It does not fly the jet or fire countermeasures.

How to use:
Maximize the map and open the WSO bezel on the left MFD. MASTER, VOICE, HUD TEXT, TX, and CHAT RX turn the main systems on or off. SURVIVAL, RWR, PICTURE, SYSTEMS, and SORTIE choose which callout groups are live. REFERENCE picks the airfield used for BRAA-style reports, PICTURE sets the callout range, and SPEED / VOLUME / PRIORITY control the voice. TEST VOICE plays a short check. Settings → Audio also has WSO Voice Volume, WSO Voice Speed, overlap, and a PLAY test button. F9 toggles the WSO MFD while the map is maximized. WSO Master Toggle can be bound under Controls.

Manual Installation:
Make sure BepInEx 5 is already set up in your Nuclear Option installation folder (the same directory as NuclearOption.exe).

Download NOMADD.WSO.dll (do not copy game or Unity system DLLs into the plugins folder).

Create a subfolder at BepInEx\plugins\NOMADD.WSO\ and place NOMADD.WSO.dll inside it.

Launch Nuclear Option and confirm in the BepInEx console or BepInEx\LogOutput.log that the plugin loads with no Harmony errors.

Maximize the map, open the WSO screen, press TEST VOICE, and fly a solo sortie to hear the callouts.

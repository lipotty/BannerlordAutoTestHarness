using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using SandBox;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Conversation;
using TaleWorlds.CampaignSystem.Encounters;
using TaleWorlds.CampaignSystem.GameState;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Settlements;
using TaleWorlds.Core;
using TaleWorlds.Library;
using TaleWorlds.MountAndBlade;
using TaleWorlds.ObjectSystem;
using TaleWorlds.ScreenSystem;
using TaleWorlds.GauntletUI.BaseTypes;
using TaleWorlds.SaveSystem.Load;

namespace BannerlordAutoTest
{
    // Standalone unattended-test module. Inert unless ModuleData\autotest.ini exists.
    public class AutoTestSubModule : MBSubModuleBase
    {
        private sealed class Phase
        {
            public int Seconds;
            public int Speed;
        }

        private sealed class SetupOp
        {
            public string Kind;
            public string Id;
            public int Value;
        }

        private sealed class AssertOp
        {
            public string Kind;
            public string Id;
            public string Op;
            public int Value;
        }

        private const string Tag = "[AUTOTEST]";
        private const int LoadTimeoutSeconds = 180;

        private string _logPath;
        private string _saveName;
        private readonly List<Phase> _phases = new List<Phase>();
        private readonly List<SetupOp> _setups = new List<SetupOp>();
        private readonly List<AssertOp> _asserts = new List<AssertOp>();
        private bool _setupDone;
        private bool _assertDone;
        private string _autoTroopId;
        private string _autoOwnsId;
        private string _uiSelect = "";
        private string _uiContinue = "";
        private string _uiConfirm = "";
        private string _uiDismiss = "";
        private int _uiTroopGuard = 0;
        private string _uiGuardTroopId = "";
        private int _trimTo = 0;
        private string _afterTroops = "";
        private int _foodBelow = 0;
        private int _foodAdd = 0;
        private string _foodItemId = "grain";
        private int _goldBelow = 0;
        private int _goldAdd = 0;
        private DateTime _lastUpkeepUtc = DateTime.MinValue;
        private bool _guardDone;
        private int _uiPhase = 0;
        private bool _uiProbed;
        private DateTime _lastUiClickUtc = DateTime.MinValue;
        private DateTime _lastUiLogUtc = DateTime.MinValue;
        private DateTime _uiPhaseSince = DateTime.UtcNow;
        private DateTime _lastGuardLogUtc = DateTime.MinValue;
        private int _startDelaySeconds = 5;
        private int _settleSeconds = 5;
        private bool _quitAfter;
        private bool _enabled;

        private DateTime _bootUtc;
        private bool _mainMenuReady;
        private bool _loadRequested;
        private DateTime _loadRequestedUtc;
        private DateTime _campaignSeenUtc = DateTime.MinValue;
        private int _phaseIndex = -1;
        private DateTime _phaseStartUtc = DateTime.MinValue;
        private DateTime _lastSpeedTickUtc = DateTime.MinValue;
        private DateTime _lastInquiryLogUtc = DateTime.MinValue;
        private int _blockedSeconds;
        private bool _finished;
        private DateTime _lastHeartbeatUtc = DateTime.MinValue;
        private string _inquiryDefault = "affirmative";
        private string _inquiryNegativeTitles = "";
        private static InquiryData _activeInquiry;

        protected override void OnSubModuleLoad()
        {
            base.OnSubModuleLoad();
            InformationManager.OnShowInquiry -= OnInquiryShown;
            InformationManager.OnShowInquiry += OnInquiryShown;
            InformationManager.OnHideInquiry -= OnInquiryHidden;
            InformationManager.OnHideInquiry += OnInquiryHidden;
            _bootUtc = DateTime.UtcNow;
            try
            {
                var asmDir = Path.GetDirectoryName(typeof(AutoTestSubModule).Assembly.Location);
                if (string.IsNullOrEmpty(asmDir)) throw new InvalidOperationException("assembly location unavailable");
                var moduleDir = Path.GetFullPath(Path.Combine(asmDir, "..", ".."));
                _logPath = Path.Combine(moduleDir, "log", "autotest.log");
                var ini = Path.Combine(moduleDir, "ModuleData", "autotest.ini");
                if (!File.Exists(ini))
                {
                    _enabled = false;
                    return;
                }
                ParseIni(File.ReadAllLines(ini));
                _enabled = _phases.Count > 0 && !string.IsNullOrEmpty(_saveName);
                Log("module | State=Loaded | Save=" + _saveName + " | Phases=" + _phases.Count + " | Result=" + (_enabled ? "OK" : "DISABLED"));
            }
            catch (Exception ex)
            {
                _enabled = false;
                Safelog("module | State=Failed | Reason=" + ex.GetType().Name + " | Result=FAIL");
            }
        }

        protected override void OnBeforeInitialModuleScreenSetAsRoot()
        {
            base.OnBeforeInitialModuleScreenSetAsRoot();
            InformationManager.OnShowInquiry -= OnInquiryShown;
            InformationManager.OnShowInquiry += OnInquiryShown;
            InformationManager.OnHideInquiry -= OnInquiryHidden;
            InformationManager.OnHideInquiry += OnInquiryHidden;
            _mainMenuReady = true;
            if (_enabled) Log("menu | State=Ready | Result=OK");
        }

        protected override void OnApplicationTick(float dt)
        {
            base.OnApplicationTick(dt);
            if (!_enabled || _finished) return;

            TryAnswerInquiry();

            try
            {
                if (!_loadRequested)
                {
                    if (_mainMenuReady && DateTime.UtcNow >= _bootUtc.AddSeconds(_startDelaySeconds))
                    {
                        _loadRequested = true;
                        _loadRequestedUtc = DateTime.UtcNow;
                        RequestLoad();
                    }
                    return;
                }

                if (Campaign.Current == null)
                {
                    if ((DateTime.UtcNow - _loadRequestedUtc).TotalSeconds > LoadTimeoutSeconds)
                    {
                        Log("load | Save=" + _saveName + " | State=Timeout | Result=FAIL");
                        _finished = true;
                    }
                    return;
                }

                if (_campaignSeenUtc == DateTime.MinValue)
                {
                    _campaignSeenUtc = DateTime.UtcNow;
                    Log("campaign | State=Ready | GameDay=" + GameDay() + " | Result=OK");
                }

                if (DateTime.UtcNow < _campaignSeenUtc.AddSeconds(_settleSeconds))
                {
                    Heartbeat("settle");
                    return;
                }

                if (!_setupDone)
                {
                    _setupDone = true;
                    ApplySetup();
                }

                TryUiStep();

                if ((DateTime.UtcNow - _lastUpkeepUtc).TotalSeconds >= 10)
                {
                    _lastUpkeepUtc = DateTime.UtcNow;
                    TryUpkeep();
                }

                if (_phaseIndex < 0)
                {
                    StartPhase(0);
                }
                else
                {
                    var p = _phases[_phaseIndex];
                    if ((DateTime.UtcNow - _lastSpeedTickUtc).TotalSeconds >= 1)
                    {
                        _lastSpeedTickUtc = DateTime.UtcNow;
                        ApplySpeed(p.Speed);
                    }
                    if (DateTime.UtcNow >= _phaseStartUtc.AddSeconds(p.Seconds))
                    {
                        Log("phase | Tag=" + PhaseTag(_phaseIndex) + " | State=End | GameDay=" + GameDay() + " | Blocked=" + _blockedSeconds + " | Result=OK");
                        if (_phaseIndex + 1 < _phases.Count) StartPhase(_phaseIndex + 1);
                        else Finish();
                        return;
                    }
                }
                Heartbeat(PhaseTag(_phaseIndex));
            }
            catch (Exception ex)
            {
                Safelog("tick | State=Error | Reason=" + ex.GetType().Name + " | Result=FAIL");
            }
        }

        private void StartPhase(int index)
        {
            _phaseIndex = index;
            _phaseStartUtc = DateTime.UtcNow;
            _lastSpeedTickUtc = DateTime.MinValue;
            _blockedSeconds = 0;
            var p = _phases[index];
            ApplySpeed(p.Speed);
            Log("phase | Tag=" + PhaseTag(index) + " | State=Start | GameDay=" + GameDay() + " | Speed=" + p.Speed + " | Result=OK");
        }

        private void TryUiStep()
        {
            try
            {
                var top = ScreenManager.TopScreen;
                if (top == null) return;

                if (!_uiProbed)
                {
                    _uiProbed = true;
                    Log("ui | Screen=" + top.GetType().Name + " | Result=Probe");
                    foreach (var layer in ScreenManager.SortedLayers)
                    {
                        if (layer == null || layer.GetType().Name != "GauntletLayer") continue;
                        var names = new List<string>();
                        foreach (var p in layer.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)) names.Add("P:" + p.Name);
                        foreach (var f in layer.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)) names.Add("F:" + f.Name);
                        Log("ui | Layer=" + layer.Name + " | Members=" + string.Join(",", names.ToArray()) + " | Result=Probe");
                    }
                }

                TryTroopGuard();

                if ((DateTime.UtcNow - _lastUiClickUtc).TotalSeconds < 3) return;

                if (_uiPhase == 2)
                {
                    var sim = PlayerEncounter.CurrentBattleSimulation;
                    if (sim != null && !sim.IsSimulationFinished)
                    {
                        if ((DateTime.UtcNow - _lastUiLogUtc).TotalSeconds >= 10)
                        {
                            _lastUiLogUtc = DateTime.UtcNow;
                            Log("ui | Wait=Battle | Result=OK");
                        }
                        return;
                    }
                    if (HasRetreatPopup() && TryClickAnyOf("否"))
                    {
                        _lastUiClickUtc = DateTime.UtcNow;
                        Log("ui | Retreat=Cancel | Result=OK");
                        return;
                    }
                }

                bool clicked = false;
                if (_uiPhase == 0)
                {
                    if (TryClickAnyOf(_uiSelect)) { _uiPhase = 1; _uiPhaseSince = DateTime.UtcNow; clicked = true; }
                    else if (TryClickAnyOf(_uiConfirm)) { _uiPhase = 2; _uiPhaseSince = DateTime.UtcNow; clicked = true; }
                    else if (TryClickAnyOf(_uiDismiss)) { _uiPhase = 2; _uiPhaseSince = DateTime.UtcNow; clicked = true; }
                }
                else if (_uiPhase == 1)
                {
                    if (TryContinueConversation())
                    {
                        _lastUiClickUtc = DateTime.UtcNow;
                        _uiPhaseSince = DateTime.UtcNow;
                        Log("ui | Continue=Api | Result=OK");
                        clicked = true;
                    }
                    else if (TryClickAnyOf(_uiContinue)) { _uiPhaseSince = DateTime.UtcNow; clicked = true; }
                    else if (TryClickAnyOf(_uiConfirm)) { _uiPhase = 2; _uiPhaseSince = DateTime.UtcNow; clicked = true; }
                }
                else
                {
                    if (TryClickAnyOf(_uiDismiss)) { _uiPhaseSince = DateTime.UtcNow; clicked = true; }
                }

                if (clicked) return;

                if (_uiPhase != 0 && (DateTime.UtcNow - _uiPhaseSince).TotalSeconds > 10 && IsMapIdle(top))
                {
                    _uiPhase = 0;
                }

                if ((DateTime.UtcNow - _lastUiLogUtc).TotalSeconds >= 10)
                {
                    _lastUiLogUtc = DateTime.UtcNow;
                    Log("ui | State=NotFound | Phase=" + _uiPhase + " | Screen=" + top.GetType().Name + " | Result=WARN");
                }
            }
            catch (Exception ex)
            {
                Safelog("ui | State=Error | Reason=" + ex.GetType().Name + " | Result=FAIL");
            }
        }

        private bool TryClickAnyOf(string csv)
        {
            if (string.IsNullOrEmpty(csv)) return false;
            var texts = new List<string>();
            foreach (var raw in csv.Split(','))
            {
                var text = raw.Trim();
                if (text.Length > 0) texts.Add(text);
            }
            if (texts.Count == 0) return false;

            var top = ScreenManager.TopScreen;
            var layers = ScreenManager.SortedLayers;
            for (int i = layers.Count - 1; i >= 0; i--)
            {
                var layer = layers[i];
                if (layer == null || layer.GetType().Name != "GauntletLayer" || !layer.IsActive) continue;
                if (IsDecorationLayer(layer.Name)) continue;
                foreach (var root in GetRootWidgets(layer))
                {
                    foreach (var text in texts)
                    {
                        string matched;
                        if (TryClickWidget(root, text, 0, out matched))
                        {
                            _lastUiClickUtc = DateTime.UtcNow;
                            Log("ui | Click=" + text + " | Label=" + matched + " | Screen=" + (top != null ? top.GetType().Name : "null") + " | Layer=" + layer.Name + " | Result=OK");
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        private static bool IsDecorationLayer(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name == "Tooltip"
                || name == "MapNameplateLayer"
                || name == "SceneLayer"
                || name == "GameNotification"
                || name == "SceneNotification"
                || name == "ChatLog"
                || name == "CameraFade"
                || name == "LoadingWindow";
        }

        private void TryTroopGuard()
        {
            if (_uiTroopGuard <= 0) return;
            try
            {
                if (PlayerEncounter.Current == null)
                {
                    _guardDone = false;
                    return;
                }
                if (_guardDone) return;
                if (PlayerEncounter.CurrentBattleSimulation != null) return;
                var party = MobileParty.MainParty;
                if (party == null) return;
                int count = party.MemberRoster.TotalManCount;
                if (count >= _uiTroopGuard)
                {
                    _guardDone = true;
                    return;
                }
                if ((DateTime.UtcNow - _lastGuardLogUtc).TotalSeconds < 10) return;
                var troop = MBObjectManager.Instance.GetObject<CharacterObject>(_uiGuardTroopId);
                if (troop == null)
                {
                    _lastGuardLogUtc = DateTime.UtcNow;
                    Log("guard | Troop=" + _uiGuardTroopId + " | State=Missing | Result=FAIL");
                    return;
                }
                int add = _uiTroopGuard - count;
                party.MemberRoster.AddToCounts(troop, add);
                _lastGuardLogUtc = DateTime.UtcNow;
                _guardDone = true;
                Log("guard | Troop=" + _uiGuardTroopId + " | Troops=" + count + "->" + (count + add) + " | Add=" + add + " | Result=OK");
            }
            catch (Exception ex)
            {
                _lastGuardLogUtc = DateTime.UtcNow;
                Safelog("guard | State=Error | Reason=" + ex.GetType().Name + " | Result=FAIL");
            }
        }

        private bool HasRetreatPopup()
        {
            var layers = ScreenManager.SortedLayers;
            for (int i = layers.Count - 1; i >= 0; i--)
            {
                var layer = layers[i];
                if (layer == null || layer.GetType().Name != "GauntletLayer" || !layer.IsActive) continue;
                if (IsDecorationLayer(layer.Name)) continue;
                foreach (var root in GetRootWidgets(layer))
                {
                    if (ContainsText(root, "撤退", 0)) return true;
                }
                return false;
            }
            return false;
        }

        private static bool ContainsText(Widget widget, string needle, int depth)
        {
            if (widget == null || depth > 14) return false;
            var typeName = widget.GetType().Name;
            if (typeName == "TextWidget" || typeName == "RichTextWidget")
            {
                var p = widget.GetType().GetProperty("Text", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                var text = p != null ? p.GetValue(widget) as string : null;
                if (!string.IsNullOrEmpty(text) && text.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            for (int i = 0; i < widget.ChildCount; i++)
            {
                if (ContainsText(widget.GetChild(i), needle, depth + 1)) return true;
            }
            return false;
        }

        private static void OnInquiryShown(InquiryData data, bool pauseGameActiveState, bool prioritize)
        {
            _activeInquiry = data;
        }

        private static void OnInquiryHidden()
        {
            _activeInquiry = null;
        }

        private void TryAnswerInquiry()
        {
            try
            {
                if (!InformationManager.IsAnyInquiryActive())
                {
                    _activeInquiry = null;
                    return;
                }
                var data = _activeInquiry;
                if (data == null)
                {
                    if ((DateTime.UtcNow - _lastUiLogUtc).TotalSeconds >= 10)
                    {
                        _lastUiLogUtc = DateTime.UtcNow;
                        Log("inquiry | State=NoData | Result=WARN");
                    }
                    return;
                }
                bool aff = data.IsAffirmativeOptionShown;
                bool neg = data.IsNegativeOptionShown;
                bool affEnabled = true;
                bool negEnabled = true;
                try { if (data.GetIsAffirmativeOptionEnabled != null) affEnabled = data.GetIsAffirmativeOptionEnabled().Item1; } catch { }
                try { if (data.GetIsNegativeOptionEnabled != null) negEnabled = data.GetIsNegativeOptionEnabled().Item1; } catch { }
                bool retreat = HasText(data.TitleText, "撤退") || HasText(data.Text, "撤退");
                bool forceNegative = retreat
                    || HasAny(data.TitleText, _inquiryNegativeTitles)
                    || HasAny(data.Text, _inquiryNegativeTitles);
                string choice;
                if (forceNegative && neg && negEnabled) choice = "negative";
                else if (string.Equals(_inquiryDefault, "negative", StringComparison.OrdinalIgnoreCase) && neg && negEnabled) choice = "negative";
                else if (aff && affEnabled) choice = "affirmative";
                else if (neg && negEnabled) choice = "negative";
                else choice = "none";
                Action action = choice == "affirmative" ? data.AffirmativeAction : (choice == "negative" ? data.NegativeAction : null);
                try { if (action != null) action(); }
                catch (Exception ex) { Safelog("inquiry | Action=" + choice + " | State=ActionError | Reason=" + ex.GetType().Name + " | Result=FAIL"); }
                InformationManager.HideInquiry();
                Log("inquiry | Title=" + Short(data.TitleText) + " | Action=" + choice + " | Result=OK");
                _activeInquiry = null;
            }
            catch (Exception ex)
            {
                Safelog("inquiry | State=Error | Reason=" + ex.GetType().Name + " | Result=FAIL");
            }
        }

        private static bool HasText(string text, string needle)
        {
            return !string.IsNullOrEmpty(text) && text.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool HasAny(string text, string csv)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(csv)) return false;
            foreach (var part in csv.Split(','))
            {
                var s = part.Trim();
                if (s.Length > 0 && text.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        private static string Short(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            return text.Length <= 40 ? text : text.Substring(0, 40);
        }

        private static bool TryContinueConversation()
        {
            try
            {
                var campaign = Campaign.Current;
                if (campaign == null) return false;
                var cm = campaign.ConversationManager;
                if (cm == null || !cm.IsConversationFlowActive) return false;
                cm.ContinueConversation();
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsMapIdle(object top)
        {
            if (top == null) return false;
            var name = top.GetType().Name;
            if (name.IndexOf("MapScreen", StringComparison.OrdinalIgnoreCase) < 0) return false;
            if (InformationManager.IsAnyInquiryActive()) return false;
            if (IsIncidentActive()) return false;
            if (PlayerEncounter.Current != null) return false;
            if (PlayerEncounter.CurrentBattleSimulation != null) return false;
            return true;
        }

        private static List<Widget> GetRootWidgets(object layer)
        {
            var result = new List<Widget>();
            var type = layer.GetType();

            var prop = type.GetProperty("MoviesAndDataSources", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (prop != null)
            {
                var list = prop.GetValue(layer) as System.Collections.IEnumerable;
                if (list != null)
                {
                    foreach (var item in list)
                    {
                        var movie = GetMember(item, "Item1");
                        var root = GetMember(movie, "RootWidget");
                        if (root is Widget w) result.Add(w);
                    }
                    if (result.Count > 0) return result;
                }
            }

            var field = type.GetField("_movieIdentifiers", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (field != null)
            {
                var list = field.GetValue(layer) as System.Collections.IEnumerable;
                if (list != null)
                {
                    foreach (var item in list)
                    {
                        var movie = GetMember(item, "Movie");
                        var root = GetMember(movie, "RootWidget");
                        if (root is Widget w) result.Add(w);
                    }
                }
            }
            return result;
        }

        private static object GetMember(object obj, string name)
        {
            if (obj == null) return null;
            var t = obj.GetType();
            var p = t.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (p != null) return p.GetValue(obj);
            var f = t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            return f != null ? f.GetValue(obj) : null;
        }

        private static bool TryClickWidget(Widget widget, string text, int depth, out string matched)
        {
            matched = null;
            if (widget == null || depth > 14) return false;
            var button = widget as ButtonWidget;
            if (button != null && button.IsVisible && !button.IsHidden && button.IsEnabled)
            {
                var label = GetWidgetText(button);
                if (!string.IsNullOrEmpty(label))
                {
                    var trimmed = label.Trim();
                    bool hit = trimmed.Equals(text, StringComparison.OrdinalIgnoreCase)
                        || (text == "完成" && trimmed.StartsWith("完成", StringComparison.OrdinalIgnoreCase) && trimmed.IndexOf("撤退", StringComparison.Ordinal) < 0)
                        || (text == "继续" && trimmed.StartsWith("继续", StringComparison.OrdinalIgnoreCase) && trimmed.IndexOf("撤退", StringComparison.Ordinal) < 0)
                        || (text.Length >= 3 && trimmed.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0);
                    if (hit && ClickWidget(button))
                    {
                        matched = trimmed;
                        return true;
                    }
                }
            }
            for (int i = 0; i < widget.ChildCount; i++)
            {
                if (TryClickWidget(widget.GetChild(i), text, depth + 1, out matched)) return true;
            }
            return false;
        }

        private static string GetWidgetText(Widget widget)
        {
            if (widget == null) return null;
            var typeName = widget.GetType().Name;
            if (typeName == "TextWidget" || typeName == "RichTextWidget")
            {
                var p = widget.GetType().GetProperty("Text", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                return p != null ? p.GetValue(widget) as string : null;
            }
            for (int i = 0; i < widget.ChildCount; i++)
            {
                var text = GetWidgetText(widget.GetChild(i));
                if (!string.IsNullOrEmpty(text)) return text;
            }
            return null;
        }

        private static bool ClickWidget(Widget widget)
        {
            var handle = FindMethod(widget.GetType(), "HandleClick");
            if (handle != null)
            {
                handle.Invoke(widget, null);
                return true;
            }
            var fire = FindMethod(widget.GetType(), "EventFired");
            if (fire != null)
            {
                fire.Invoke(widget, new object[] { "Click", new object[0] });
                return true;
            }
            return false;
        }

        private static MethodInfo FindMethod(Type type, string name)
        {
            while (type != null)
            {
                var m = type.GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (m != null) return m;
                type = type.BaseType;
            }
            return null;
        }

        private static bool IsIncidentActive()
        {
            try
            {
                var top = ScreenManager.TopScreen;
                if (top == null) return false;
                var p = top.GetType().GetProperty("IsMapIncidentActive", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                var value = p != null ? p.GetValue(top) : null;
                return value is bool && (bool)value;
            }
            catch { return false; }
        }

        private void ApplySpeed(int speed)
        {
            try
            {
                var c = Campaign.Current;
                if (c == null) return;
                var active = Game.Current != null && Game.Current.GameStateManager != null ? Game.Current.GameStateManager.ActiveState : null;
                if (!(active is MapState) || InformationManager.IsAnyInquiryActive())
                {
                    _blockedSeconds++;
                    if ((DateTime.UtcNow - _lastInquiryLogUtc).TotalSeconds >= 10)
                    {
                        _lastInquiryLogUtc = DateTime.UtcNow;
                        Log("speed | State=Blocked | Kind=" + (active is MapState ? "inquiry" : "state") + " | Active=" + (active != null ? active.GetType().Name : "null") + " | Incident=" + (IsIncidentActive() ? "1" : "0") + " | BlockedSeconds=" + _blockedSeconds + " | Result=WARN");
                    }
                    return;
                }
                if (speed == 2 && c.SpeedUpMultiplier < 2f) c.SpeedUpMultiplier = 4f;
                c.SetTimeSpeed(speed);
                Log("speed | Set=" + speed + " | Mult=" + c.SpeedUpMultiplier.ToString("0.##", CultureInfo.InvariantCulture) + " | Mode=" + ((int)c.TimeControlMode).ToString(CultureInfo.InvariantCulture) + " | Lock=" + c.TimeControlModeLock + " | Menu=" + (c.CurrentMenuContext != null) + " | GameHour=" + GameHour() + " | Result=OK");
            }
            catch (Exception ex)
            {
                Safelog("speed | Set=" + speed + " | State=Error | Reason=" + ex.GetType().Name + " | Result=FAIL");
            }
        }

        private void Finish()
        {
            _finished = true;
            if (!_assertDone)
            {
                _assertDone = true;
                RunAsserts();
            }
            Log("run | State=Finished | GameDay=" + GameDay() + " | Result=OK");
            if (!_quitAfter) return;
            try
            {
                var mi = typeof(Game).GetMethod("ExecuteQuit", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (mi != null)
                {
                    mi.Invoke(Game.Current, null);
                    return;
                }
            }
            catch { }
            Safelog("run | State=QuitUnavailable | Result=WARN");
        }

        private void RequestLoad()
        {
            try
            {
                Log("load | Save=" + _saveName + " | State=Request | Result=OK");
                LoadResult lr = MBSaveLoad.LoadSaveGameData(_saveName);
                if (lr == null)
                {
                    Log("load | Save=" + _saveName + " | State=ReturnedNull | Result=FAIL");
                    _finished = true;
                    return;
                }
                MBGameManager.StartNewGame(new SandBoxGameManager(lr));
                Log("load | Save=" + _saveName + " | State=Started | Result=OK");
            }
            catch (Exception ex)
            {
                Safelog("load | Save=" + _saveName + " | State=Error | Reason=" + ex.GetType().Name + " | Result=FAIL");
                _finished = true;
            }
        }

        private void Heartbeat(string phase)
        {
            if ((DateTime.UtcNow - _lastHeartbeatUtc).TotalSeconds < 5) return;
            _lastHeartbeatUtc = DateTime.UtcNow;
            Log("heartbeat | Phase=" + phase + " | GameDay=" + GameDay() + " | GameHour=" + GameHour() + " | Result=OK");
        }

        private string PhaseTag(int index)
        {
            if (index < 0 || index >= _phases.Count) return "none";
            return "p" + (index + 1) + "-" + SpeedTag(_phases[index].Speed);
        }

        private static string SpeedTag(int speed)
        {
            if (speed == 1) return "1x";
            if (speed == 2) return "4x";
            return "s" + speed;
        }

        private static string GameDay()
        {
            try { return ((int)CampaignTime.Now.ToDays).ToString(CultureInfo.InvariantCulture); }
            catch { return "?"; }
        }

        private static string GameHour()
        {
            try { return ((int)CampaignTime.Now.ToHours).ToString(CultureInfo.InvariantCulture); }
            catch { return "?"; }
        }

        private void ParseIni(string[] lines)
        {
            var section = string.Empty;
            foreach (var raw in lines)
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                if (line.StartsWith("[") && line.EndsWith("]"))
                {
                    section = line.Substring(1, line.Length - 2).Trim().ToLowerInvariant();
                    continue;
                }
                var i = line.IndexOf('=');
                if (i <= 0) continue;
                var key = line.Substring(0, i).Trim().ToLowerInvariant();
                var val = line.Substring(i + 1).Trim();

                if (section == "setup")
                {
                    if (key == "gold")
                    {
                        int g;
                        if (int.TryParse(val, out g)) _setups.Add(new SetupOp { Kind = "gold", Value = g });
                    }
                    else if (key == "troops")
                    {
                        AddTroopSetup(val);
                    }
                    continue;
                }
                if (section == "assert")
                {
                    AddAssert(key, val);
                    continue;
                }

                switch (key)
                {
                    case "save":
                        _saveName = val;
                        break;
                    case "phases":
                        foreach (var part in val.Split(','))
                        {
                            var p = part.Trim();
                            if (p.Length == 0) continue;
                            var at = p.IndexOf('@');
                            if (at <= 0) continue;
                            int sec;
                            int spd;
                            if (!int.TryParse(p.Substring(0, at), out sec)) continue;
                            if (!int.TryParse(p.Substring(at + 1), out spd)) continue;
                            if (sec <= 0) continue;
                            _phases.Add(new Phase { Seconds = sec, Speed = spd });
                        }
                        break;
                    case "startdelay":
                        int.TryParse(val, out _startDelaySeconds);
                        break;
                    case "settle":
                        int.TryParse(val, out _settleSeconds);
                        break;
                    case "quitafter":
                        _quitAfter = val == "1" || val.Equals("true", StringComparison.OrdinalIgnoreCase);
                        break;
                    case "select":
                        _uiSelect = val;
                        break;
                    case "continue":
                        _uiContinue = val;
                        break;
                    case "confirm":
                        _uiConfirm = val;
                        break;
                    case "dismiss":
                        _uiDismiss = val;
                        break;
                    case "troopguard":
                        int.TryParse(val, out _uiTroopGuard);
                        break;
                    case "guardtroop":
                        _uiGuardTroopId = val;
                        break;
                    case "trimto":
                        int.TryParse(val, out _trimTo);
                        break;
                    case "after":
                        _afterTroops = val;
                        break;
                    case "default":
                        _inquiryDefault = val;
                        break;
                    case "negativetitles":
                        _inquiryNegativeTitles = val;
                        break;
                    case "foodbelow":
                        int.TryParse(val, out _foodBelow);
                        break;
                    case "foodadd":
                        int.TryParse(val, out _foodAdd);
                        break;
                    case "fooditem":
                        _foodItemId = val;
                        break;
                    case "goldbelow":
                        int.TryParse(val, out _goldBelow);
                        break;
                    case "goldadd":
                        int.TryParse(val, out _goldAdd);
                        break;
                }
            }
        }

        private void AddTroopSetup(string val)
        {
            var c = val.LastIndexOf(':');
            if (c <= 0) return;
            int n;
            if (!int.TryParse(val.Substring(c + 1), out n)) return;
            _setups.Add(new SetupOp { Kind = "troops", Id = val.Substring(0, c).Trim(), Value = n });
        }

        private void AddAssert(string key, string val)
        {
            var c = val.LastIndexOf(':');
            var id = string.Empty;
            var expr = val.Trim();
            if (c > 0)
            {
                id = val.Substring(0, c).Trim();
                expr = val.Substring(c + 1).Trim();
            }

            var op = "=";
            var num = 0;
            if (expr.StartsWith(">=")) { op = ">="; int.TryParse(expr.Substring(2), out num); }
            else if (expr.StartsWith("<=")) { op = "<="; int.TryParse(expr.Substring(2), out num); }
            else if (expr.StartsWith(">")) { op = ">"; int.TryParse(expr.Substring(1), out num); }
            else if (expr.StartsWith("<")) { op = "<"; int.TryParse(expr.Substring(1), out num); }
            else if (expr.StartsWith("=")) { op = "="; int.TryParse(expr.Substring(1), out num); }
            else int.TryParse(expr, out num);

            _asserts.Add(new AssertOp { Kind = key, Id = id, Op = op, Value = num });
        }

        private void ApplySetup()
        {
            foreach (var op in _setups)
            {
                try
                {
                    if (op.Kind == "gold") EnsureGold(op.Value);
                    else if (op.Kind == "troops") AddTroops(op.Id, op.Value);
                }
                catch (Exception ex)
                {
                    Safelog("setup | Op=" + op.Kind + " | Id=" + op.Id + " | State=Error | Reason=" + ex.GetType().Name + " | Result=FAIL");
                }
            }
            if (_trimTo > 0)
            {
                try
                {
                    var party = MobileParty.MainParty;
                    if (party != null)
                    {
                        int regulars = party.MemberRoster.TotalRegulars;
                        if (regulars > _trimTo)
                        {
                            party.MemberRoster.RemoveNumberOfNonHeroTroopsRandomly(regulars - _trimTo);
                            Log("setup | Op=trim | Regulars=" + regulars + "->" + _trimTo + " | Result=OK");
                        }
                    }
                }
                catch (Exception ex)
                {
                    Safelog("setup | Op=trim | State=Error | Reason=" + ex.GetType().Name + " | Result=FAIL");
                }
            }
            if (!string.IsNullOrEmpty(_afterTroops))
            {
                foreach (var part in _afterTroops.Split(','))
                {
                    var kv = part.Split(':');
                    int n;
                    if (kv.Length == 2 && int.TryParse(kv[1].Trim(), out n))
                    {
                        try { AddTroops(kv[0].Trim(), n); }
                        catch (Exception ex) { Safelog("setup | Op=after | Id=" + kv[0].Trim() + " | State=Error | Reason=" + ex.GetType().Name + " | Result=FAIL"); }
                    }
                }
            }
            Log("setup | State=Done | Gold=" + CurrentGold() + " | AutoTroop=" + (_autoTroopId ?? "-") + " | AutoOwns=" + (_autoOwnsId ?? "-") + " | Result=OK");
        }

        private void AddTroops(string id, int count)
        {
            if (MobileParty.MainParty == null) throw new InvalidOperationException("no main party");
            CharacterObject troop;
            if (string.Equals(id, "auto", StringComparison.OrdinalIgnoreCase))
            {
                troop = null;
                foreach (var e in MobileParty.MainParty.MemberRoster.GetTroopRoster())
                {
                    if (e.Character != null && !e.Character.IsHero && e.Number > 0)
                    {
                        troop = e.Character;
                        break;
                    }
                }
            }
            else
            {
                troop = MBObjectManager.Instance.GetObject<CharacterObject>(id);
            }
            if (troop == null) throw new InvalidOperationException("troop not found");
            MobileParty.MainParty.MemberRoster.AddToCounts(troop, count);
            _autoTroopId = troop.StringId;
            Log("setup | Op=troops | Troop=" + troop.StringId + " | Add=" + count + " | Result=OK");
        }

        private void EnsureGold(int target)
        {
            var current = CurrentGold();
            if (current >= target) return;
            SetGold(target);
        }

        private static void SetGold(int value)
        {
            var pi = typeof(Hero).GetProperty("Gold", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (pi == null || !pi.CanWrite) throw new InvalidOperationException("gold setter unavailable");
            pi.SetValue(Hero.MainHero, value);
        }

        private void TryUpkeep()
        {
            try
            {
                if (MobileParty.MainParty == null) return;
                var party = MobileParty.MainParty;
                if (PlayerEncounter.Current == null && _uiTroopGuard > 0 && party.MemberRoster.TotalManCount < _uiTroopGuard)
                {
                    var troop = MBObjectManager.Instance.GetObject<CharacterObject>(_uiGuardTroopId);
                    if (troop != null)
                    {
                        int old = party.MemberRoster.TotalManCount;
                        party.MemberRoster.AddToCounts(troop, _uiTroopGuard - old);
                        Log("upkeep | Troops=" + old + "->" + party.MemberRoster.TotalManCount + " | Troop=" + _uiGuardTroopId + " | Result=OK");
                    }
                    else
                    {
                        Log("upkeep | Troop=" + _uiGuardTroopId + " | State=Missing | Result=FAIL");
                    }
                }
                if (_foodBelow > 0)
                {
                    int oldFood = party.ItemRoster.TotalFood;
                    if (oldFood < _foodBelow)
                    {
                        var item = MBObjectManager.Instance.GetObject<ItemObject>(_foodItemId);
                        if (item != null)
                        {
                            party.ItemRoster.AddToCounts(item, _foodAdd);
                            Log("upkeep | Food=" + oldFood + "->" + party.ItemRoster.TotalFood + " | Add=" + _foodAdd + " | Result=OK");
                        }
                        else
                        {
                            Log("upkeep | FoodItem=" + _foodItemId + " | State=Missing | Result=FAIL");
                        }
                    }
                }
                if (_goldBelow > 0)
                {
                    int gold = CurrentGold();
                    if (gold >= 0 && gold < _goldBelow)
                    {
                        int target = gold + _goldAdd;
                        SetGold(target);
                        Log("upkeep | Gold=" + gold + "->" + target + " | Add=" + _goldAdd + " | Result=OK");
                    }
                }
            }
            catch (Exception ex)
            {
                Safelog("upkeep | State=Error | Reason=" + ex.GetType().Name + " | Result=FAIL");
            }
        }

        private static int CurrentGold()
        {
            try { return Hero.MainHero != null ? Hero.MainHero.Gold : -1; }
            catch { return -1; }
        }

        private void RunAsserts()
        {
            foreach (var a in _asserts)
            {
                var actual = "?";
                var pass = false;
                try
                {
                    if (a.Kind == "gold")
                    {
                        var v = CurrentGold();
                        actual = v.ToString(CultureInfo.InvariantCulture);
                        pass = Compare(v, a.Op, a.Value);
                    }
                    else if (a.Kind == "troops")
                    {
                        var id = a.Id;
                        if (string.Equals(id, "auto", StringComparison.OrdinalIgnoreCase)) id = _autoTroopId;
                        var troop = string.IsNullOrEmpty(id) ? null : MBObjectManager.Instance.GetObject<CharacterObject>(id);
                        var v = troop != null ? MobileParty.MainParty.MemberRoster.GetTroopCount(troop) : -1;
                        actual = v.ToString(CultureInfo.InvariantCulture);
                        pass = Compare(v, a.Op, a.Value);
                    }
                    else if (a.Kind == "party")
                    {
                        var v = MobileParty.MainParty != null ? MobileParty.MainParty.MemberRoster.TotalManCount : -1;
                        actual = v.ToString(CultureInfo.InvariantCulture);
                        pass = Compare(v, a.Op, a.Value);
                    }
                    else if (a.Kind == "owns")
                    {
                        var n = CountOwnedSettlements(a.Id);
                        actual = n.ToString(CultureInfo.InvariantCulture);
                        pass = Compare(n, a.Op, a.Value);
                    }
                }
                catch (Exception ex)
                {
                    actual = "error:" + ex.GetType().Name;
                }
                Log("assert | Kind=" + a.Kind + " | Id=" + (a.Id ?? string.Empty) + " | Op=" + a.Op + a.Value.ToString(CultureInfo.InvariantCulture) + " | Actual=" + actual + " | Result=" + (pass ? "PASS" : "FAIL"));
            }
        }

        private int CountOwnedSettlements(string id)
        {
            if (Clan.PlayerClan == null) return -1;
            if (!string.IsNullOrEmpty(id) && !string.Equals(id, "auto", StringComparison.OrdinalIgnoreCase))
            {
                var s = Settlement.Find(id);
                var ok = s != null && s.OwnerClan == Clan.PlayerClan;
                if (ok) _autoOwnsId = s.StringId;
                return ok ? 1 : 0;
            }
            var owned = Settlement.All.Where(x => x.OwnerClan == Clan.PlayerClan).ToList();
            if (owned.Count > 0) _autoOwnsId = owned[0].StringId;
            return owned.Count;
        }

        private static bool Compare(int actual, string op, int expected)
        {
            if (op == ">=") return actual >= expected;
            if (op == "<=") return actual <= expected;
            if (op == ">") return actual > expected;
            if (op == "<") return actual < expected;
            return actual == expected;
        }

        private static string Ascii(string text)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            var sb = new StringBuilder(text.Length);
            foreach (var c in text)
            {
                if (c < 128) sb.Append(c);
                else sb.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }

        private void Log(string message)
        {
            var safe = Ascii(message);
            try
            {
                if (string.IsNullOrEmpty(_logPath)) return;
                var dir = Path.GetDirectoryName(_logPath);
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                var line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " | " + Tag + " " + safe + Environment.NewLine;
                File.AppendAllText(_logPath, line, Encoding.ASCII);
            }
            catch { }
            try { Debug.Print(Tag + " " + safe); } catch { }
        }

        private void Safelog(string message)
        {
            try { Log(message); } catch { }
        }
    }
}

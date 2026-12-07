using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using CustomRemoteKey.Native;

namespace CustomRemoteKey.Behaviours.Views
{
    /// <summary>ホットキーの物理入力と、一覧からの選択を提供する設定 UI。</summary>
    public sealed class HotKeyBehaviourView : IBehaviourView
    {
        readonly HotKeyBehaviour behaviour;
        readonly Button captureButton = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        readonly Button pickerButton = new Button
        {
            Content = "⌄",
            MinWidth = 36,
            Padding = new Thickness(10, 0),
            Margin = new Thickness(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        readonly ContextMenu picker = new ContextMenu();
        readonly MenuItem modifierStatus = new MenuItem { IsEnabled = false };

        bool acceptingKeyInput;
        bool pickerOpen;
        bool draftWin;
        bool draftCtrl;
        bool draftShift;
        bool draftAlt;
        int draftKey;
        bool draftExtended;

        public HotKeyBehaviourView(HotKeyBehaviour behaviour)
        {
            this.behaviour = behaviour;

            captureButton.Click += (s, e) => ToggleSettingMode();
            captureButton.Unloaded += (s, e) => ExitAllModes();

            BuildPicker();
            picker.Opened += (s, e) => BeginPickerMode();
            picker.Closed += (s, e) => EndPickerMode();
            pickerButton.ContextMenu = picker;
            pickerButton.Click += (s, e) =>
            {
                ExitSettingMode();
                picker.Open(pickerButton);
            };

            ToolTip.SetTip(pickerButton, "その他のキーを一覧から選択");
            ToolTip.SetShowDelay(pickerButton, 500);
            AutomationProperties.SetName(pickerButton, "キー一覧を開く");
            AutomationProperties.SetName(captureButton, "キーを実際に押して設定");

            UpdateDisplay();
        }

        public bool IsPickerOpen => pickerOpen;

        public void Build(StackPanel parent)
        {
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
            row.Children.Add(captureButton);
            Grid.SetColumn(pickerButton, 1);
            row.Children.Add(pickerButton);
            parent.Children.Add(row);
        }

        void BuildPicker()
        {
            picker.Items.Add(modifierStatus);
            picker.Items.Add(new Separator());

            foreach (var group in HotKeyCatalog.Groups)
            {
                var groupItem = new MenuItem { Header = group.Name };
                foreach (var entry in group.Entries)
                {
                    var selected = entry;
                    var item = new MenuItem { Header = entry.Name };
                    item.Click += (s, e) => CommitPickerSelection(selected);
                    groupItem.Items.Add(item);
                }
                picker.Items.Add(groupItem);
            }
        }

        void ToggleSettingMode()
        {
            if (acceptingKeyInput)
            {
                ExitSettingMode();
                return;
            }

            ResetDraft();
            acceptingKeyInput = true;
            MainWindow.Instance.IsInHotKeySetting = true;
            MainWindow.Instance.ActiveHotKeyView = this;
            UpdateDisplay();
        }

        void ExitSettingMode()
        {
            acceptingKeyInput = false;
            if (MainWindow.Instance != null)
                MainWindow.Instance.IsInHotKeySetting = false;
            UpdateDisplay();
        }

        void BeginPickerMode()
        {
            ResetDraft();
            pickerOpen = true;
            MainWindow.Instance.ActiveHotKeyView = this;
            UpdateModifierStatus();
        }

        void EndPickerMode()
        {
            pickerOpen = false;
            ResetDraft();
            if (MainWindow.Instance != null && ReferenceEquals(MainWindow.Instance.ActiveHotKeyView, this))
                MainWindow.Instance.ActiveHotKeyView = null;
        }

        void ExitAllModes()
        {
            ExitSettingMode();
            if (pickerOpen) picker.Close();
            if (MainWindow.Instance != null && ReferenceEquals(MainWindow.Instance.ActiveHotKeyView, this))
                MainWindow.Instance.ActiveHotKeyView = null;
        }

        void ResetDraft()
        {
            draftWin = draftCtrl = draftShift = draftAlt = false;
            draftKey = 0;
            draftExtended = false;
        }

        /// <summary>物理入力モードでグローバルフックが拾ったキーを取り込む。</summary>
        public void ApplyKeyDown(int keyCode)
        {
            if (!acceptingKeyInput) return;

            if (IsShift(keyCode)) draftShift = true;
            else if (IsControl(keyCode)) draftCtrl = true;
            else if (IsAlt(keyCode)) draftAlt = true;
            else if (IsWin(keyCode)) draftWin = true;
            else
            {
                draftKey = keyCode;
                draftExtended = false;
            }

            UpdateDisplay();
        }

        /// <summary>主キーを離した時だけ物理入力を確定する。</summary>
        public bool CompleteSetting(int keyCode)
        {
            if (!acceptingKeyInput || draftKey == 0 || keyCode != draftKey) return false;
            CommitDraft();
            ExitSettingMode();
            if (MainWindow.Instance != null && ReferenceEquals(MainWindow.Instance.ActiveHotKeyView, this))
                MainWindow.Instance.ActiveHotKeyView = null;
            return true;
        }

        /// <summary>Flyout 中の修飾キー状態を更新する。イベント自体の抑止は MainWindow が行う。</summary>
        public void ApplyPickerModifier(int keyCode, bool pressed)
        {
            if (!pickerOpen) return;
            if (IsShift(keyCode)) draftShift = pressed;
            else if (IsControl(keyCode)) draftCtrl = pressed;
            else if (IsAlt(keyCode)) draftAlt = pressed;
            else if (IsWin(keyCode)) draftWin = pressed;
            UpdateModifierStatus();
        }

        void CommitPickerSelection(HotKeyCatalog.Entry entry)
        {
            if (!pickerOpen) return;
            draftKey = entry.Key;
            draftExtended = entry.IsExtended;
            CommitDraft();
            UpdateDisplay();
            MainWindow.Instance?.MarkConfigDirty();
        }

        void CommitDraft()
        {
            behaviour.HasWin = draftWin;
            behaviour.HasCtrl = draftCtrl;
            behaviour.HasShift = draftShift;
            behaviour.HasAlt = draftAlt;
            behaviour.Key = draftKey;
            behaviour.IsExtendedKey = draftExtended;
        }

        void UpdateDisplay()
        {
            captureButton.Content = acceptingKeyInput
                ? "入力中: " + Describe(draftWin, draftCtrl, draftShift, draftAlt, draftKey, draftExtended)
                : Describe(behaviour);
        }

        void UpdateModifierStatus()
        {
            string modifiers = Describe(draftWin, draftCtrl, draftShift, draftAlt, 0, false);
            modifierStatus.Header = modifiers == "未設定"
                ? "修飾キーを押しながら選択できます"
                : "現在の修飾キー: " + modifiers;
        }

        public static bool IsModifier(int keyCode) =>
            IsShift(keyCode) || IsControl(keyCode) || IsAlt(keyCode) || IsWin(keyCode);

        static bool IsShift(int keyCode) => keyCode == 0x10 || keyCode == 0xA0 || keyCode == 0xA1;
        static bool IsControl(int keyCode) => keyCode == 0x11 || keyCode == 0xA2 || keyCode == 0xA3;
        static bool IsAlt(int keyCode) => keyCode == 0x12 || keyCode == 0xA4 || keyCode == 0xA5;
        static bool IsWin(int keyCode) => keyCode == 0x5B || keyCode == 0x5C;

        public static string Describe(HotKeyBehaviour b)
        {
            if (b == null) return "未設定";
            return Describe(b.HasWin, b.HasCtrl, b.HasShift, b.HasAlt, b.Key, b.IsExtendedKey);
        }

        static string Describe(bool win, bool ctrl, bool shift, bool alt, int key, bool extended)
        {
            if (!win && !ctrl && !shift && !alt && key == 0) return "未設定";

            string text = string.Empty;
            if (win) text += "Win + ";
            if (ctrl) text += "Ctrl + ";
            if (shift) text += "Shift + ";
            if (alt) text += "Alt + ";
            if (key != 0)
                text += extended && key == 0x0D ? "NumPad Enter" : VirtualKeys.Name(key);

            return text.TrimEnd(' ', '+');
        }
    }
}

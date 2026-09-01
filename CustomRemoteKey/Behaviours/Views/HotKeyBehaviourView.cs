using ModernWpf.Controls;
using System;
using System.Windows.Controls;

namespace CustomRemoteKey.Behaviours.Views
{
    /// <summary>
    /// ホットキーの設定UI。キーの表示名の整形もここで行う
    /// (System.Windows.Forms.KeysConverter に依存するため、データ層には置かない)。
    /// </summary>
    public sealed class HotKeyBehaviourView : IBehaviourView
    {
        readonly HotKeyBehaviour behaviour;
        readonly Button settingButton = new Button();
        readonly TextBlock keyName = new TextBlock();

        bool acceptingKeyInput;

        public HotKeyBehaviourView(HotKeyBehaviour behaviour)
        {
            this.behaviour = behaviour;

            settingButton.Content = "ボタンを押して設定変更";
            settingButton.Click += (s, e) => ToggleSettingMode();
            settingButton.Unloaded += (s, e) => ExitSettingMode();

            UpdateKeyName();
        }

        public void Build(SimpleStackPanel parent)
        {
            parent.Children.Add(settingButton);
            parent.Children.Add(keyName);
        }

        void ToggleSettingMode()
        {
            acceptingKeyInput = !acceptingKeyInput;

            if (acceptingKeyInput)
            {
                behaviour.Clear();
                MainWindow.Instance.IsInHotKeySetting = true;
                MainWindow.Instance.ActiveHotKeyView = this;
                settingButton.Content = "変更中";
            }
            else
            {
                ExitSettingMode();
            }
        }

        void ExitSettingMode()
        {
            acceptingKeyInput = false;
            settingButton.Content = "ボタンを押して設定変更";
            if (MainWindow.Instance != null)
            {
                MainWindow.Instance.IsInHotKeySetting = false;
                if (ReferenceEquals(MainWindow.Instance.ActiveHotKeyView, this))
                    MainWindow.Instance.ActiveHotKeyView = null;
            }
        }

        /// <summary>グローバルフックが拾ったキーを取り込む。</summary>
        public void ApplyKeyDown(int keyCode)
        {
            if (!acceptingKeyInput) return;

            if (keyCode == 160 || keyCode == 161) behaviour.HasShift = true;
            else if (keyCode == 162 || keyCode == 163) behaviour.HasCtrl = true;
            else if (keyCode == 164 || keyCode == 165) behaviour.HasAlt = true;
            else if (keyCode == 91 || keyCode == 92) behaviour.HasWin = true;
            else behaviour.Key = keyCode;

            UpdateKeyName();
        }

        /// <summary>キーを離した時点で設定完了とする。</summary>
        public void CompleteSetting()
        {
            if (!acceptingKeyInput) return;
            ExitSettingMode();
        }

        void UpdateKeyName()
        {
            keyName.Text = "キー：" + Describe(behaviour);
        }

        public static string Describe(HotKeyBehaviour b)
        {
            if (b == null) return "未設定";
            if (!b.HasWin && !b.HasCtrl && !b.HasShift && !b.HasAlt && b.Key == 0)
                return "未設定";

            string text = string.Empty;
            if (b.HasWin) text += "Win + ";
            if (b.HasCtrl) text += "Control + ";
            if (b.HasShift) text += "Shift + ";
            if (b.HasAlt) text += "Alt + ";

            if (b.Key != 0)
            {
                var converter = new System.Windows.Forms.KeysConverter();
                text += converter.ConvertToString(b.Key);
            }

            return text.TrimEnd(' ', '+');
        }
    }
}

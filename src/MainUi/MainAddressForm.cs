using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace RemoteDesk
{
    internal sealed class MainAddressForm : Form
    {
        private readonly AddressBookEntry _existing;
        private readonly IList<AddressBookEntry> _book;
        private readonly MainInputBox _name;
        private readonly MainInputBox _target;
        private readonly MainInputBox _password;
        private readonly MainInputBox _notes;
        private readonly MainCheck _forgetPassword;
        private readonly FlatButton _passwordEye;
        private readonly MainNote _error;
        private readonly Panel _body;
        private readonly bool _hasSavedPassword;

        public MainAddressForm(AddressBookEntry existing, string presetTarget, string presetName, IList<AddressBookEntry> book)
        {
            _existing = existing;
            _book = book ?? new List<AddressBookEntry>();
            _hasSavedPassword = existing != null && !string.IsNullOrEmpty(existing.PasswordProtected);
            MainDialogs.Prepare(this, existing == null ? "Thêm vào danh bạ" : "Sửa thông tin máy", false);
            int width = Theme.S(540);
            int pad = Theme.S(26);
            int inner = width - pad * 2;
            _body = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Surface, AutoScroll = true };
            var footer = new MainDialogFooter();
            var cancel = footer.AddButton("Hủy", null, FlatKind.Secondary);
            var save = footer.AddButton("Lưu", Glyphs.Save, FlatKind.Primary, 128);
            cancel.Click += (s, e) =>
            {
                DialogResult = DialogResult.Cancel;
                Close();
            };
            save.Click += (s, e) => Save();
            int y = Theme.S(22);
            var heading = MainDialogs.Heading(existing == null ? "Thêm máy vào danh bạ" : "Sửa thông tin máy", Theme.Surface);
            heading.Bounds = new Rectangle(pad, y, inner, Theme.S(34));
            _body.Controls.Add(heading);
            y += Theme.S(46);
            y = AddCaption("Tên gợi nhớ", pad, y, inner);
            _name = new MainInputBox(12f) { Placeholder = "Ví dụ: Máy kế toán, Laptop của Lan" };
            _name.Box.MaxLength = 80;
            _name.Bounds = new Rectangle(pad, y, inner, Theme.S(46));
            _body.Controls.Add(_name);
            y += Theme.S(46) + Theme.S(12);
            y = AddCaption("ID hoặc địa chỉ IP", pad, y, inner);
            _target = new MainInputBox(13f) { Placeholder = "123 456 789 hoặc 192.168.1.10" };
            _target.Box.MaxLength = 255;
            _target.AddButton(Glyphs.Keyboard, "123", () => ToggleKeypad(_target, true));
            _target.Bounds = new Rectangle(pad, y, inner, Theme.S(48));
            _body.Controls.Add(_target);
            y += Theme.S(48) + Theme.S(12);
            y = AddCaption("Mật khẩu (không bắt buộc)", pad, y, inner);
            _password = new MainInputBox(12f, true) { Placeholder = _hasSavedPassword ? "Để trống để giữ mật khẩu đã lưu" : "Lưu mật khẩu để kết nối nhanh bằng một chạm" };
            _password.Box.MaxLength = 128;
            _passwordEye = _password.AddButton(Glyphs.Eye, "Hiện", TogglePasswordVisible);
            _password.AddButton(Glyphs.Keyboard, "ABC", () => ToggleKeypad(_password, false));
            _password.Bounds = new Rectangle(pad, y, inner, Theme.S(46));
            _body.Controls.Add(_password);
            y += Theme.S(46) + Theme.S(6);
            if (_hasSavedPassword)
            {
                _forgetPassword = new MainCheck("Xóa mật khẩu đã lưu", false) { BackColor = Theme.Surface };
                _forgetPassword.Bounds = new Rectangle(pad, y, Math.Min(inner, _forgetPassword.PreferredWidth), _forgetPassword.Height);
                _body.Controls.Add(_forgetPassword);
                y += _forgetPassword.Height + Theme.S(4);
            }
            var passwordNote = new MainNote("Mật khẩu được mã hóa bằng tài khoản Windows của bạn và chỉ dùng trên máy này.", Theme.TextMuted, Theme.Small);
            _body.Controls.Add(passwordNote);
            passwordNote.Width = inner;
            passwordNote.Location = new Point(pad, y);
            y += passwordNote.Height + Theme.S(12);
            y = AddCaption("Ghi chú", pad, y, inner);
            _notes = new MainInputBox(10.5f, false, true) { Placeholder = "" };
            _notes.Box.MaxLength = 1000;
            _notes.Bounds = new Rectangle(pad, y, inner, Theme.S(84));
            _body.Controls.Add(_notes);
            y += Theme.S(84) + Theme.S(10);
            _error = new MainNote("", Theme.Danger, Theme.Font(9.5f, FontStyle.Bold)) { Fill = MainPaint.DangerLight, Visible = false };
            _body.Controls.Add(_error);
            _error.Width = inner;
            _error.Location = new Point(pad, y);
            y += Theme.S(8);
            _errorTop = y - Theme.S(8);
            Controls.Add(_body);
            Controls.Add(footer);
            _contentHeight = y;
            _footerHeight = footer.Height;
            FitHeight(_contentHeight);
            if (existing != null)
            {
                _name.Text = existing.Name ?? "";
                _target.Text = MainText.DisplayTarget(existing.Target);
                _notes.Text = existing.Notes ?? "";
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(presetTarget)) _target.Text = MainText.DisplayTarget(presetTarget);
                if (!string.IsNullOrWhiteSpace(presetName)) _name.Text = presetName.Trim();
            }
        }

        private readonly int _errorTop;
        private readonly int _contentHeight;
        private readonly int _footerHeight;

        public AddressBookEntry Result { get; private set; }

        private static int MaxClientHeight()
        {
            try { return Screen.PrimaryScreen.WorkingArea.Height * 92 / 100; }
            catch { return Theme.S(660); }
        }

        private void FitHeight(int contentHeight)
        {
            int bodyHeight = Math.Min(contentHeight, Math.Max(Theme.S(160), MaxClientHeight() - _footerHeight));
            var minSize = contentHeight > bodyHeight ? new Size(0, contentHeight) : Size.Empty;
            if (_body.AutoScrollMinSize != minSize) _body.AutoScrollMinSize = minSize;
            var size = new Size(Theme.S(540), bodyHeight + _footerHeight);
            if (ClientSize != size) ClientSize = size;
        }

        private int AddCaption(string text, int x, int y, int width)
        {
            var caption = MainDialogs.FieldCaption(text, Theme.Surface);
            caption.Bounds = new Rectangle(x, y, width, Theme.S(22));
            _body.Controls.Add(caption);
            return y + Theme.S(26);
        }

        private void ToggleKeypad(MainInputBox input, bool numeric)
        {
            input.FocusBox(false);
            MainTouchKeypad.Toggle(input.Box, input, numeric, input == _target ? (Action)(() => _password.FocusBox(true)) : Save);
        }

        private void TogglePasswordVisible()
        {
            _password.Password = !_password.Password;
            _passwordEye.Checked = !_password.Password;
            if (!Glyphs.Available) _passwordEye.Text = _password.Password ? "Hiện" : "Ẩn";
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (_target.Text.Length == 0) _target.FocusBox(false);
            else _name.FocusBox(true);
        }

        private void ShowError(string text, MainInputBox focus)
        {
            _error.Text = text;
            _error.Visible = true;
            FitHeight(_contentHeight + _error.Height + Theme.S(8));
            _error.Location = new Point(_error.Left, _errorTop + _body.AutoScrollPosition.Y);
            focus?.FocusBox(true);
            if (_body.IsHandleCreated) _body.ScrollControlIntoView(_error);
        }

        private void Save()
        {
            MainTouchKeypad.CloseCurrent();
            string error = MainConnector.ValidateTarget(_target.Text, out string normalized);
            if (error != null)
            {
                ShowError(error, _target);
                return;
            }
            foreach (var other in _book)
            {
                if (other == null || other == _existing) continue;
                if (MainText.SameTarget(other.Target, normalized))
                {
                    string otherName = string.IsNullOrWhiteSpace(other.Name) ? MainText.DisplayTarget(other.Target) : other.Name.Trim();
                    ShowError("Máy này đã có trong danh bạ với tên “" + otherName + "”.", _target);
                    return;
                }
            }
            string name = (_name.Text ?? "").Trim();
            string password = (_password.Text ?? "").Trim();
            string protectedPassword;
            if (password.Length > 0)
            {
                try { protectedPassword = AppConfig.ProtectSecret(password) ?? ""; }
                catch (Exception ex)
                {
                    Log.Warn("Không mã hóa được mật khẩu: " + ex.Message);
                    ShowError("Không lưu được mật khẩu trên máy này. Hãy để trống mật khẩu rồi thử lại.", _password);
                    return;
                }
            }
            else if (_hasSavedPassword && (_forgetPassword == null || !_forgetPassword.Checked))
            {
                protectedPassword = _existing.PasswordProtected;
            }
            else
            {
                protectedPassword = "";
            }
            Result = new AddressBookEntry
            {
                Name = name.Length > 0 ? name : MainText.DisplayTarget(normalized),
                Target = normalized,
                PasswordProtected = protectedPassword,
                Notes = (_notes.Text ?? "").Trim(),
                LastUsedUtcTicks = _existing != null ? _existing.LastUsedUtcTicks : 0
            };
            DialogResult = DialogResult.OK;
            Close();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape)
            {
                if (MainTouchKeypad.IsOpenFor(_target.Box) || MainTouchKeypad.IsOpenFor(_password.Box))
                {
                    MainTouchKeypad.CloseCurrent();
                    return true;
                }
                DialogResult = DialogResult.Cancel;
                Close();
                return true;
            }
            if (keyData == Keys.Enter && !_notes.Box.Focused)
            {
                if (_target.Box.Focused && _password.Text.Length == 0 && !_hasSavedPassword)
                {
                    _password.FocusBox(true);
                    return true;
                }
                Save();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            MainTouchKeypad.CloseCurrent();
            base.OnFormClosing(e);
        }
    }
}

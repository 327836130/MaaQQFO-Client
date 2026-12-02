using System.Runtime.InteropServices;

namespace QQFO.P81;

internal static class CharacterPicker
{
    internal static Character? Select(List<Character> characters, Func<List<Character>> scan, Func<bool> stopping, long? controllerHwnd)
    {
        Character? result = null;
        var picker = new Thread(() =>
        {
            using var window = new Form
            {
                Text = "QQ幻想 · 选择人物", Width = 850, Height = 370,
                StartPosition = FormStartPosition.CenterScreen, ShowInTaskbar = true, TopMost = true
            };
            using var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false };
            foreach (var (title, width) in new[] { ("人物", 110), ("运行期 ID", 90), ("等级", 52), ("地图", 110),
                         ("PID", 70), ("窗口", 235), ("状态", 140) })
                list.Columns.Add(title, width);
            using var refresh = new Button { Text = "刷新", AutoSize = true };
            using var select = new Button { Text = "选择", AutoSize = true, Enabled = false };
            using var cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
            using var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40 };
            buttons.Controls.AddRange([refresh, select, cancel]);
            window.Controls.Add(list);
            window.Controls.Add(buttons);
            window.CancelButton = cancel;
            using var watch = new System.Windows.Forms.Timer { Interval = 250 };
            watch.Tick += (_, _) =>
            {
                try
                {
                    if (stopping()) window.DialogResult = DialogResult.Cancel;
                }
                catch (Exception e)
                {
                    Console.Error.WriteLine(e.Message);
                    window.DialogResult = DialogResult.Cancel;
                }
            };
            void ShowCharacters(IEnumerable<Character> values)
            {
                list.Items.Clear();
                foreach (var value in values)
                {
                    var item = new ListViewItem([value.Name ?? "", value.RuntimeId?.ToString() ?? "",
                        value.Level?.ToString() ?? "", value.Map ?? "", value.Client.Pid.ToString(),
                        $"{(value.Client.Hwnd == controllerHwnd ? "[MAA 当前窗口] " : "")}0x{value.Client.Hwnd:X} {value.Client.Title}", value.Occupied ? $"已绑定 · {value.BindingConfiguration ?? "读取中"}" :
                        value.CurrentBinding ? $"当前绑定 · {value.BindingConfiguration}" : value.Status]) { Tag = value };
                    if (value.Occupied) item.ForeColor = SystemColors.GrayText;
                    list.Items.Add(item);
                }
                select.Enabled = false;
            }
            refresh.Click += (_, _) => ShowCharacters(scan());
            list.SelectedIndexChanged += (_, _) => select.Enabled =
                list.SelectedItems.Count == 1 && list.SelectedItems[0].Tag is Character { Status: "readable", Occupied: false };
            select.Click += (_, _) =>
            {
                if (list.SelectedItems.Count != 1 || list.SelectedItems[0].Tag is not Character { Status: "readable", Occupied: false } chosen)
                    return;
                result = chosen;
                window.DialogResult = DialogResult.OK;
            };
            ShowCharacters(characters);
            watch.Start();
            DialogDisplay.Show(window);
        });
        picker.SetApartmentState(ApartmentState.STA);
        picker.Start();
        picker.Join();
        return result;
    }
}

internal static class DialogDisplay
{
    internal static void Show(Form window)
    {
        window.Shown += (_, _) =>
        {
            // MFA starts Agents with SW_HIDE. Explicitly show the first dialog after WinForms consumes that startup state.
            const uint showWithoutMoving = 0x0040 | 0x0001 | 0x0002 | 0x0004;
            if (!SetWindowPos(window.Handle, 0, 0, 0, 0, 0, showWithoutMoving))
                Console.Error.WriteLine($"P81_DIALOG_SHOW_FAILED {Marshal.GetLastWin32Error()}");
            window.Activate();
            Console.WriteLine($"P81_DIALOG_VISIBLE {Native.IsWindowVisible(window.Handle)}");
        };
        window.ShowDialog();
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
}

using System.Drawing;
using System.Windows.Forms;

Application.EnableVisualStyles();
var form = new Form { Text = "PromptPolisher 测试窗口", Width = 650, Height = 420, StartPosition = FormStartPosition.CenterScreen };
var label = new Label { Text = "测试用文字", Left = 20, Top = 20, AutoSize = true };
var input = new TextBox { AccessibleName = "测试用文字", Left = 20, Top = 50, Width = 580, Height = 150, Multiline = true, ScrollBars = ScrollBars.Vertical };
var otherLabel = new Label { Text = "另一个输入框", Left = 20, Top = 220, AutoSize = true };
var other = new TextBox { AccessibleName = "另一个输入框", Left = 20, Top = 250, Width = 580 };
var password = new TextBox { AccessibleName = "测试密码框", Left = 20, Top = 300, Width = 400, UseSystemPasswordChar = true };
var focusButton = new Button { Text = "聚焦测试用文字", Left = 440, Top = 298, Width = 160 };
focusButton.Click += (_, _) => { form.Activate(); input.Focus(); };
form.Controls.AddRange(new Control[] { label, input, otherLabel, other, password, focusButton });
Application.Run(form);

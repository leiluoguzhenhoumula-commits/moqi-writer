using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;

namespace Moqi
{
    sealed partial class Reader
    {
        string templateFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LianYe", "Templates");
        static readonly string[] templateNames = { "会议纪要", "工作周报", "项目计划书", "个人简历" };

        void InitializeTemplates()
        {
            Find<Button>("StartTemplate").Click += (s, e) => TemplateMenu("StartTemplate");
            Find<Button>("TemplatesButton").Click += (s, e) => TemplateMenu("TemplatesButton");
        }

        void TemplateMenu(string anchor)
        {
            var menu = new ContextMenu { PlacementTarget = Find<Button>(anchor), Placement = PlacementMode.Bottom,
                FontFamily = window.FontFamily, FontSize = 14, MinWidth = 224 };
            Action<string, Action> add = (label, action) =>
            {
                var item = new MenuItem { Header = label.Replace("_", "__"), Padding = new Thickness(7, 6, 10, 6) };
                item.Click += (s, e) => action();
                menu.Items.Add(item);
            };
            add("空白文档", NewDocument);
            menu.Items.Add(new Separator());
            foreach (string name in templateNames) add(name, () => NewFromTemplate(name));
            menu.Items.Add(new Separator());
            add("从本地 DOCX 新建…", async () =>
            {
                var open = new Microsoft.Win32.OpenFileDialog { Title = "选择要作为模板的文档", Filter = "Word 文档|*.docx" };
                if (open.ShowDialog(window) == true) await OpenTemplateAsync(open.FileName);
            });
            if (HasWord) add("保存为个人模板…", SaveTemplate);
            try
            {
                if (Directory.Exists(templateFolder))
                {
                    var files = Directory.GetFiles(templateFolder, "*.docx").Where(f => !Path.GetFileName(f).StartsWith("~$")).OrderBy(f => f).ToList();
                    if (files.Count != 0)
                    {
                        menu.Items.Add(new Separator());
                        menu.Items.Add(new MenuItem { Header = "个人模板", IsEnabled = false, ToolTip = templateFolder });
                        foreach (var file in files)
                            add(Path.GetFileNameWithoutExtension(file), async () => await OpenTemplateAsync(file));
                    }
                }
            }
            catch (IOException) { Notice("暂时无法读取个人模板文件夹。"); }
            catch (UnauthorizedAccessException) { Notice("没有权限读取个人模板文件夹。"); }
            menu.IsOpen = true;
        }

        Task OpenTemplateAsync(string path)
        {
            if (!String.Equals(Path.GetExtension(path), ".docx", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("请选择 DOCX 文档。");
            return LoadFileAsync(path, null, true);
        }

        void SaveTemplate()
        {
            var name = AskText("保存个人模板", "输入模板名。将保存当前正文和常用版式，去掉批注和修订记录。",
                Path.GetFileNameWithoutExtension(documentName), false);
            if (name == null) return;
            try
            {
                string path = TemplateFile(name);
                if (String.Equals(path, documentPath, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("当前正在编辑这个模板文件，请换一个模板名。");
                if (File.Exists(path) && MessageBox.Show(window, "替换同名个人模板“" + name + "”？", "保存个人模板",
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                WriteTemplate(name);
                Notice("已保存个人模板“" + name + "”。在「模板」菜单中选择它即可新建副本。");
            }
            catch (Exception error) { Notice("未能保存模板。" + error.Message); }
        }

        string TemplateFile(string name)
        {
            if (String.IsNullOrWhiteSpace(name) || name.Length > 60 || name.EndsWith(".") ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.StartsWith("~$") ||
                System.Text.RegularExpressions.Regex.IsMatch(name, @"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                throw new IOException("请输入不含特殊符号的有效模板名，最多 60 个字符。");
            return Path.Combine(templateFolder, name + ".docx");
        }

        void WriteTemplate(string name)
        {
            var path = TemplateFile(name);
            Directory.CreateDirectory(templateFolder);
            // A fresh package keeps the visible content, without old review parts or author metadata.
            WordWriter.Save(wordScroll.Document, null, path, pageLayout);
        }

        void NewFromTemplate(string name)
        {
            if (!ConfirmChanges()) return;
            if (pending != null) pending.Cancel();
            var doc = WordBook.EmptyDocument();
            string today = DateTime.Today.ToString("yyyy 年 M 月 d 日");
            Action<string> heading = s => TemplateLine(doc, s, 1);
            Action<string> body = s => TemplateLine(doc, s, 2);
            Action<string> info = s => TemplateLine(doc, s, 3);
            TemplateLine(doc, name == "个人简历" ? "[姓名]   ·   [目标岗位]" : name, 0);
            switch (name)
            {
                case "会议纪要":
                    info(today + "     /     [地点或会议链接]     /     记录人  [姓名]");
                    body("参会人员    [填写参会人员及所属团队]");
                    heading("议题与结论");
                    body("01    [议题名称]     [讨论要点和最终决定]");
                    body("02    [议题名称]     [讨论要点和最终决定]");
                    heading("行动清单");
                    TemplateTable(doc, "待办事项", "负责人", "完成日期");
                    heading("下次会议");
                    body("[时间、待确认事项及会前准备]");
                    break;
                case "工作周报":
                    info("[姓名]     /     [部门]     /     [本周开始日期] 至 [结束日期]");
                    heading("本周成果");
                    body("[本周最重要的进展及其对团队目标的影响]");
                    TemplateTable(doc, "工作事项", "完成情况", "结果或数据");
                    heading("问题与支持");
                    body("[遇到的困难、已尝试的办法和需要的支持]");
                    heading("下周重点");
                    body("01    [任务与预期成果]     [交付日期]");
                    body("02    [任务与预期成果]     [交付日期]");
                    break;
                case "项目计划书":
                    info("[项目名称]     /     负责人  [姓名]     /     " + today);
                    heading("背景与目标");
                    body("[说明要解决的问题、服务对象和衡量成功的指标]");
                    heading("范围与交付物");
                    body("[列出本期交付内容、验收人及验收标准]");
                    heading("里程碑");
                    TemplateTable(doc, "阶段", "交付物", "负责人", "截止日期");
                    heading("资源与风险");
                    body("[估算人员与预算，列出主要风险及备选方案]");
                    break;
                case "个人简历":
                    info("[所在城市]     /     [联系电话]     /     [电子邮箱]");
                    heading("个人简介");
                    body("[简述工作年限、专业方向和最有代表性的成果]");
                    heading("工作经历");
                    body("[公司名称]    ·    [职位]                                  [入职年月] — [离职年月]");
                    body("•  [说明负责的业务、具体行动与可量化的成果]");
                    heading("项目经历");
                    body("[项目名称]    ·    [担任角色]");
                    body("•  [描述项目目标、个人贡献及成效]");
                    heading("教育与技能");
                    body("[学校]    ·    [专业及学历]    ·    [毕业年月]");
                    body("[技能、证书及语言能力]");
                    break;
            }
            ShowDocument(name, null, null, doc, null, DateTime.MinValue);
        }

        void TemplateLine(FlowDocument doc, string text, int kind)
        {
            var line = new Paragraph(new Run(text)) { FontSize = new[] { 30, 20, 16, 14 }[kind],
                LineHeight = new[] { 44, 32, 27, 24 }[kind], Margin = new Thickness(0, kind == 1 ? 14 : 0, 0, kind == 3 ? 18 : 7) };
            if (kind < 2)
            {
                WordHeading.SetLevel(line, kind);
                line.FontWeight = FontWeights.SemiBold;
                line.Foreground = (Brush)window.Resources["Accent"];
            }
            if (kind == 3) line.Foreground = (Brush)window.Resources["Muted"];
            doc.Blocks.Add(line);
        }

        void TemplateTable(FlowDocument doc, params string[] headers)
        {
            var table = new Table { CellSpacing = 0, Margin = new Thickness(0, 5, 0, 8), Tag = Guid.NewGuid() };
            var rows = new TableRowGroup();
            table.RowGroups.Add(rows);
            for (int i = 0; i < 3; i++)
            {
                var row = new TableRow();
                rows.Rows.Add(row);
                foreach (string header in headers)
                {
                    var p = new Paragraph(new Run(i == 0 ? header : "")) { Margin = new Thickness(0), FontSize = 15 };
                    var cell = new TableCell(p) { Tag = Guid.NewGuid(), BorderBrush = Brushes.LightSlateGray, BorderThickness = new Thickness(.5),
                        Padding = new Thickness(8, 4, 8, 4) };
                    if (i == 0)
                    {
                        cell.Background = (Brush)window.Resources["ActiveTool"];
                        p.Foreground = (Brush)window.Resources["Accent"];
                        p.FontWeight = FontWeights.Bold;
                    }
                    row.Cells.Add(cell);
                }
            }
            doc.Blocks.Add(table);
        }
    }
}

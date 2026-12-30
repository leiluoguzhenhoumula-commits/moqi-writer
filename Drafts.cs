using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace Moqi
{
    // The OS drops the exclusive lease on process exit, including a crash.
    // No stale process IDs or clock-based guesses about other open windows.
    sealed class DraftSlot : IDisposable
    {
        readonly FileStream lease;
        internal readonly string FileName;
        internal readonly string DocumentName;

        DraftSlot(string path)
        {
            FileName = path;
            DocumentName = Path.GetFileNameWithoutExtension(path).Substring(33);
            lease = new FileStream(Path.ChangeExtension(path, ".lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        }

        internal static DraftSlot Create(string folder, string name)
        {
            Directory.CreateDirectory(folder);
            string title = Path.GetFileNameWithoutExtension(name);
            if (String.IsNullOrEmpty(title)) title = "未命名文档";
            if (title.Length > 64) title = title.Substring(0, Char.IsHighSurrogate(title[63]) ? 63 : 64);
            return new DraftSlot(Path.Combine(folder, Guid.NewGuid().ToString("N") + "_" + title + ".docx"));
        }

        internal static DraftSlot Acquire(string path)
        {
            var slot = new DraftSlot(path);
            if (File.Exists(path)) return slot;
            slot.Dispose();
            throw new FileNotFoundException("草稿已移走或已在其他窗口中处理。");
        }

        internal static IEnumerable<FileInfo> Available(string folder)
        {
            if (!Directory.Exists(folder)) yield break;
            foreach (var file in new DirectoryInfo(folder).GetFiles("*.docx").OrderByDescending(f => f.LastWriteTimeUtc))
            {
                Guid id;
                if (file.Name.Length <= 38 || file.Name[32] != '_' || !Guid.TryParseExact(file.Name.Substring(0, 32), "N", out id)
                    || !String.Equals(file.Extension, ".docx", StringComparison.OrdinalIgnoreCase)
                    || (file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                try { using (Acquire(file.FullName)) { } }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
                yield return file;
            }
        }

        public void Dispose() { lease.Dispose(); }
    }

    sealed partial class Reader
    {
        string recoveryFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LianYe", "Recovery");
        readonly DispatcherTimer draftTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(10) };
        DraftSlot draft;
        int draftRevision = -1;
        bool saveToFile, draftFailed, restoring, decidingChanges, closeConfirmed;
        DateTime lastAutoSave;

        void InitializeRecovery()
        {
            draftTimer.Tick += (sender, args) => AutoSave();
            Find<Button>("AutoSaveButton").Click += (sender, args) => ShowAutoSaveOptions();
            Find<Button>("RestoreDraft").Click += async (sender, args) => await RecoverSelected();
            Find<Button>("DeleteDraft").Click += (sender, args) => DeleteSelected();
            window.Loaded += (sender, args) => ListDrafts();
            window.Closed += (sender, args) =>
            {
                draftTimer.Stop();
                if (closeConfirmed || !modified) EndDraft();
                else if (draft != null) draft.Dispose();
            };
        }

        void ScheduleDraft()
        {
            // Starting an already-running timer does not postpone the next save.
            if (!draftTimer.IsEnabled) draftTimer.Start();
            UpdateDraftLabel();
        }

        void UpdateDraftLabel()
        {
            var button = Find<Button>("AutoSaveButton");
            string label = saveToFile ? "自动写入" : "自动保存";
            if (draftFailed) label = "草稿保存失败";
            else if (modified && draftRevision == editRevision) label = "草稿已存 " + lastAutoSave.ToString("HH:mm");
            else if (!modified && saveToFile && lastAutoSave != default(DateTime)) label = "已自动保存 " + lastAutoSave.ToString("HH:mm");
            button.Content = label + "  ▾";
            button.ToolTip = saveToFile ? "有修改时每 10 秒自动更新当前文档" : "有修改时每 10 秒自动保存本地草稿，原文件保持不变";
        }

        void ShowAutoSaveOptions()
        {
            var menu = new ContextMenu { PlacementTarget = Find<Button>("AutoSaveButton"), Placement = PlacementMode.Top };
            menu.Items.Add(new MenuItem { Header = "每 10 秒自动保存本地草稿", IsEnabled = false });
            var direct = new MenuItem { Header = "同时自动更新当前 .docx 文件", IsCheckable = true,
                IsChecked = saveToFile, IsEnabled = documentPath != null && !saveCopy };
            direct.Click += (sender, args) =>
            {
                saveToFile = direct.IsChecked;
                if (modified) ScheduleDraft();
                UpdateDraftLabel();
            };
            menu.Items.Add(direct);
            if (!direct.IsEnabled)
                menu.Items.Add(new MenuItem { Header = "先用 Ctrl+S 保存文档，即可开启", IsEnabled = false });
            menu.IsOpen = true;
        }

        void AutoSave()
        {
            draftTimer.Stop();
            if (closed || !HasWord || !modified || settingDocument) return;
            try
            {
                if (draftRevision != editRevision)
                {
                    if (draft == null) draft = DraftSlot.Create(recoveryFolder, documentName);
                    WordWriter.Save(wordScroll.Document, originalBook, draft.FileName, pageLayout, null, ReviewForSave());
                    draftRevision = editRevision;
                    lastAutoSave = DateTime.Now;
                    draftFailed = false;
                }
                if (Editing && saveToFile && documentPath != null && !saveCopy)
                {
                    if (decidingChanges || pending != null) draftTimer.Start();
                    else if (SaveTo(documentPath)) lastAutoSave = DateTime.Now;
                    else saveToFile = false; // keep the valid draft on a conflict
                }
            }
            catch (Exception error)
            {
                if (!draftFailed) Notice("自动保存草稿失败，请按 Ctrl+S 手动保存。" + error.Message);
                draftFailed = true;
                draftTimer.Start();
            }
            UpdateDraftLabel();
        }

        void EndDraft()
        {
            draftTimer.Stop();
            draftRevision = -1;
            lastAutoSave = default(DateTime);
            draftFailed = false;
            if (draft == null) return;
            try { File.Delete(draft.FileName); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            finally { draft.Dispose(); draft = null; }
        }

        void ListDrafts()
        {
            var list = Find<ComboBox>("DraftList");
            list.Items.Clear();
            try
            {
                foreach (var item in DraftSlot.Available(recoveryFolder))
                {
                    string title = Path.GetFileNameWithoutExtension(item.Name).Substring(33);
                    list.Items.Add(new ComboBoxItem { Tag = item.FullName, Content = item.LastWriteTime.ToString("yyyy-MM-dd HH:mm") + "    " + title });
                }
            }
            catch (Exception error) { Notice("无法检查本地草稿。" + error.Message); }
            SetVisible("RecoveryBar", list.Items.Count > 0);
            Find<TextBlock>("RecoveryTitle").Text = "可恢复的草稿（" + list.Items.Count + "）";
            if (list.Items.Count > 0) list.SelectedIndex = 0;
        }

        void AdoptDraft(DraftSlot slot)
        {
            draft = slot;
            modified = true;
            draftRevision = editRevision;
            lastAutoSave = File.GetLastWriteTime(slot.FileName);
            UpdateFileName();
            UpdateStatus();
            Notice("已恢复为独立副本。请按 Ctrl+S 选择保存位置。");
        }

        async Task RecoverSelected()
        {
            var item = Find<ComboBox>("DraftList").SelectedItem as ComboBoxItem;
            if (item == null || restoring || printing) return;
            DraftSlot slot = null;
            restoring = true;
            Find<Border>("RecoveryBar").IsEnabled = false;
            try
            {
                slot = DraftSlot.Acquire((string)item.Tag);
                await LoadFileAsync(slot.FileName, slot);
            }
            catch (Exception error) { Notice("无法恢复这份草稿。" + error.Message); }
            finally
            {
                if (slot != null && slot != draft) slot.Dispose();
                restoring = false;
                Find<Border>("RecoveryBar").IsEnabled = true;
                if (!closed) ListDrafts();
            }
        }

        void DeleteSelected()
        {
            var item = Find<ComboBox>("DraftList").SelectedItem as ComboBoxItem;
            if (item == null || restoring) return;
            if (MessageBox.Show(window, "确定永久删除这份草稿吗？\n" + item.Content, "墨栖文档",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            try
            {
                using (var slot = DraftSlot.Acquire((string)item.Tag)) File.Delete(slot.FileName);
            }
            catch (Exception error) { Notice("无法删除草稿。" + error.Message); }
            ListDrafts();
        }
    }
}

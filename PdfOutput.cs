using System;
using System.IO;
using System.Printing;
using System.Runtime.InteropServices;
using System.Threading;

namespace Moqi
{
    // Only the local Windows PDF driver may be used for unattended export.
    // A physical queue is used exclusively through an accepted PrintDialog.
    static class PdfOutput
    {
        internal static bool IsPdfQueue(PrintQueue queue)
        {
            return String.Equals(queue.QueueDriver.Name, "Microsoft Print To PDF", StringComparison.OrdinalIgnoreCase);
        }

        internal static string FindPrinter()
        {
            using (var server = new LocalPrintServer())
            using (var queues = server.GetPrintQueues(new[] { EnumeratedPrintQueueTypes.Local }))
            {
                foreach (var queue in queues)
                    if (IsPdfQueue(queue)) return queue.FullName;
            }
            throw new InvalidOperationException("请先在 Windows 功能中启用 Microsoft Print to PDF。");
        }

        internal static void Write(string queue, string title, byte[] xps, string path, int expectedPages, System.Windows.Size size)
        {
            string temp = Path.Combine(Path.GetDirectoryName(path), ".moqi-" + Guid.NewGuid().ToString("N") + ".pdf");
            try
            {
                Submit(queue, title, xps, temp);
                using (var check = PdfBook.LoadAsync(temp, null, CancellationToken.None).GetAwaiter().GetResult())
                {
                    if (check.Pages.Length != expectedPages)
                        throw new InvalidDataException("生成的 PDF 页数与预期不符，原文件已保留。");
                    foreach (var page in check.Pages)
                        if (Math.Abs(page.Width - size.Width) > 3 || Math.Abs(page.Height - size.Height) > 3)
                            throw new InvalidDataException("PDF 打印机未能使用预览中的纸张规格，请调整纸张或方向。");
                }
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        [StructLayout(LayoutKind.Sequential)]
        struct JobStatus
        {
            internal int Id, Document, Page, Total, Completion, Error;
        }

        [ComImport, Guid("5AB89B06-8194-425F-AB3B-D7A96E350161"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IPrintJob
        {
            void Cancel();
            void GetJobStatus(out JobStatus status);
        }

        [ComImport, Guid("7A77DC5F-45D6-4DFF-9307-D8CB846347CA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IJobStream
        {
            void Read(IntPtr buffer, int count, out int read);
            void Write([In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] byte[] buffer, int count, out int written);
            void Close();
        }

        [DllImport("XpsPrint.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int StartXpsPrintJob(string printer, string title, string target, IntPtr progress,
            IntPtr completion, IntPtr pageMask, int maskLength, out IPrintJob job, out IJobStream stream, IntPtr ticket);

        static void Submit(string printer, string title, byte[] data, string path)
        {
            using (var done = new ManualResetEvent(false))
            {
                IPrintJob job = null;
                IJobStream output = null;
                try
                {
                    Marshal.ThrowExceptionForHR(StartXpsPrintJob(printer, title, path, IntPtr.Zero,
                        done.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, 0, out job, out output, IntPtr.Zero));
                    int written;
                    output.Write(data, data.Length, out written);
                    if (written != data.Length) throw new IOException("文档发送不完整。");
                    output.Close();
                    if (!done.WaitOne(TimeSpan.FromMinutes(2))) throw new TimeoutException("等待 PDF 打印服务超时。");
                    JobStatus status;
                    job.GetJobStatus(out status);
                    if (status.Completion != 1)
                    {
                        Marshal.ThrowExceptionForHR(status.Error);
                        throw new IOException("PDF 打印服务取消了任务。");
                    }
                }
                catch
                {
                    if (job != null) try { job.Cancel(); } catch (COMException) { }
                    throw;
                }
                finally
                {
                    if (output != null) Marshal.ReleaseComObject(output);
                    if (job != null) Marshal.ReleaseComObject(job);
                }
            }
        }
    }
}

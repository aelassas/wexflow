using Awazira.Pdf;
using Awazira.Pdf.Layout;
using System;
using System.IO;
using System.Xml.Linq;
using Wexflow.Core;

namespace Wexflow.Tasks.TextToPdf
{
    public class TextToPdf : Task
    {
        public TextToPdf(XElement xe, Workflow wf) : base(xe, wf)
        {
        }

        public override TaskStatus Run()
        {
            Workflow.CancellationTokenSource.Token.ThrowIfCancellationRequested();
            Info("Generating PDF files from TEXT files...");

            var success = true;
            var atLeastOneSuccess = false;
            var files = SelectFiles();

            foreach (var file in files)
            {
                try
                {
                    Workflow.CancellationTokenSource.Token.ThrowIfCancellationRequested();
                    var pdfPath = Path.Combine(Workflow.WorkflowTempFolder,
                        $"{Path.GetFileNameWithoutExtension(file.FileName)}_{DateTime.Now:yyyy-MM-dd-HH-mm-ss-fff}.pdf");
                    var content = File.ReadAllText(file.Path);

                    // Same page layout as the .NET Framework task: A4, 36 pt margins, 12 pt Helvetica, 18 pt leading
                    Pdf.Compose(d => d
                            .Master(m => m.Size(PageSizes.A4).Margin(36))
                            .Flow(f => f.Text(content, size: 12, lineHeight: 1.5)))
                        .Save(pdfPath);

                    Files.Add(new FileInf(pdfPath, Id));
                    InfoFormat("PDF {0} generated from the file {1}", pdfPath, file.Path);
                    atLeastOneSuccess = true;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception e)
                {
                    ErrorFormat("An error occured while converting the file {0}", e, file.Path);
                    success = false;
                }
                finally
                {
                    if (!Workflow.CancellationTokenSource.Token.IsCancellationRequested)
                    {
                        WaitOne();
                    }
                }
            }

            var status = Status.Success;

            if (!success && atLeastOneSuccess)
            {
                status = Status.Warning;
            }
            else if (!success)
            {
                status = Status.Error;
            }

            Info("Task finished.");
            return new TaskStatus(status);
        }
    }
}

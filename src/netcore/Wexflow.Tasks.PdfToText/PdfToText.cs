using Awazira.Pdf;
using Awazira.Pdf.Extract;
using System;
using System.IO;
using System.Xml.Linq;
using Wexflow.Core;

namespace Wexflow.Tasks.PdfToText
{
    public class PdfToText : Task
    {
        public PdfToText(XElement xe, Workflow wf) : base(xe, wf)
        {
        }

        public override TaskStatus Run()
        {
            Workflow.CancellationTokenSource.Token.ThrowIfCancellationRequested();
            Info("Extracting TEXT from PDF files...");

            var success = true;
            var atLeastOneSuccess = false;
            var files = SelectFiles();

            foreach (var pdfFile in files)
            {
                try
                {
                    Workflow.CancellationTokenSource.Token.ThrowIfCancellationRequested();
                    var textPath = Path.Combine(Workflow.WorkflowTempFolder,
                        $"{Path.GetFileNameWithoutExtension(pdfFile.FileName)}_{DateTime.Now:yyyy-MM-dd-HH-mm-ss-fff}.txt");

                    using (var pdf = PdfFile.Open(pdfFile.Path))
                    {
                        File.WriteAllText(textPath, PdfExtractor.ExtractText(pdf));
                    }

                    Files.Add(new FileInf(textPath, Id));
                    InfoFormat("Text file {0} generated from the file {1}", textPath, pdfFile.Path);
                    atLeastOneSuccess = true;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception e)
                {
                    ErrorFormat("An error occured while converting the file {0}", e, pdfFile.Path);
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

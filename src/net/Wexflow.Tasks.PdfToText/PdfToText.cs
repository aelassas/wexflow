using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Xml.Linq;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using Wexflow.Core;
using Path = System.IO.Path;

namespace Wexflow.Tasks.PdfToText
{
    public class PdfToText : Task
    {
        public PdfToText(XElement xe, Workflow wf)
            : base(xe, wf)
        {
        }

        public override TaskStatus Run()
        {
            Info("Extracting text from PDF files...");

            var success = true;
            var atLeastOneSucceed = false;

            var files = SelectFiles();

            if (files.Length > 0)
            {
                foreach (var pdfFile in files)
                {
                    try
                    {
                        var textPath = Path.Combine(Workflow.WorkflowTempFolder,
                            $"{Path.GetFileNameWithoutExtension(pdfFile.FileName)}_{DateTime.Now:yyyy-MM-dd-HH-mm-ss-fff}.txt");

                        using (var writer = new StreamWriter(textPath, false, Encoding.UTF8))
                        using (var document = PdfDocument.Open(pdfFile.Path))
                        {
                            foreach (var page in document.GetPages())
                            {
                                var currentText = ContentOrderTextExtractor.GetText(page);
                                writer.WriteLine(currentText);
                            }
                        }

                        Files.Add(new FileInf(textPath, Id));
                        InfoFormat("Text file {0} generated from the file {1}", textPath, pdfFile.Path);

                        if (!atLeastOneSucceed)
                        {
                            atLeastOneSucceed = true;
                        }
                    }
                    catch (ThreadAbortException)
                    {
                        throw;
                    }
                    catch (Exception e)
                    {
                        ErrorFormat("An error occurred while converting the file {0}", e, pdfFile.Path);
                        success = false;
                    }
                }
            }

            var status = Status.Success;

            if (!success && atLeastOneSucceed)
            {
                status = Status.Warning;
            }
            else if (!success)
            {
                status = Status.Error;
            }

            Info("Task finished.");
            return new TaskStatus(status, false);
        }
    }
}
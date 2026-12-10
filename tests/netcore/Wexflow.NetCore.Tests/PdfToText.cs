using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.IO;

namespace Wexflow.NetCore.Tests
{
    [TestClass]
    public class PdfToText
    {
        private static readonly string PdfToTextFolder = @"C:\WexflowTesting\PdfToText\";
        private static readonly string SearchPattern = "*.txt";

        [TestInitialize]
        public void TestInitialize()
        {
            Helper.DeleteFiles(PdfToTextFolder, SearchPattern);
        }

        [TestCleanup]
        public void TestCleanup()
        {
            Helper.DeleteFiles(PdfToTextFolder, SearchPattern);
        }

        [TestMethod]
        public async System.Threading.Tasks.Task PdfToTextTest()
        {
            var files = GetFiles();
            Assert.AreEqual(0, files.Length);
            _ = await Helper.StartWorkflow(176);
            files = GetFiles();
            Assert.AreEqual(1, files.Length);
            StringAssert.Contains(File.ReadAllText(files[0]), "Lorem ipsum");
        }

        private static string[] GetFiles()
        {
            return Helper.GetFiles(PdfToTextFolder, SearchPattern, SearchOption.TopDirectoryOnly);
        }
    }
}

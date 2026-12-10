using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.IO;

namespace Wexflow.NetCore.Tests
{
    [TestClass]
    public class HtmlToPdf
    {
        private static readonly string HtmlToPdfFolder = @"C:\WexflowTesting\HtmlToPdf\";

        [TestInitialize]
        public void TestInitialize()
        {
            Helper.DeleteFiles(HtmlToPdfFolder);
        }

        [TestCleanup]
        public void TestCleanup()
        {
            Helper.DeleteFiles(HtmlToPdfFolder);
        }

        [TestMethod]
        public async System.Threading.Tasks.Task HtmlToPdfTest()
        {
            var files = GetFiles();
            Assert.AreEqual(0, files.Length);
            _ = await Helper.StartWorkflow(178);
            files = GetFiles();
            Assert.AreEqual(1, files.Length);
        }

        private static string[] GetFiles()
        {
            return Helper.GetFiles(HtmlToPdfFolder, "*.pdf", SearchOption.TopDirectoryOnly);
        }
    }
}

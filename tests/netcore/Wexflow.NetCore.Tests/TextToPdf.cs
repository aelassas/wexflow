using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.IO;

namespace Wexflow.NetCore.Tests
{
    [TestClass]
    public class TextToPdf
    {
        private static readonly string TextToPdfFolder = @"C:\WexflowTesting\TextToPdf\";

        [TestInitialize]
        public void TestInitialize()
        {
            Helper.DeleteFiles(TextToPdfFolder);
        }

        [TestCleanup]
        public void TestCleanup()
        {
            Helper.DeleteFiles(TextToPdfFolder);
        }

        [TestMethod]
        public async System.Threading.Tasks.Task TextToPdfTest()
        {
            var files = GetFiles();
            Assert.AreEqual(0, files.Length);
            _ = await Helper.StartWorkflow(177);
            files = GetFiles();
            Assert.AreEqual(1, files.Length);
        }

        private static string[] GetFiles()
        {
            return Helper.GetFiles(TextToPdfFolder, "*.pdf", SearchOption.TopDirectoryOnly);
        }
    }
}

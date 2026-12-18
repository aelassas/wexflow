using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.IO;
using System.Threading;

namespace Wexflow.NetCore.Tests
{
    [TestClass]
    public class Cron
    {
        private static readonly string CronFolder = @"C:\WexflowTesting\Cron";

        private static string GetCronWorkflowXml(bool enabled)
        {
            return $@"<?xml version='1.0' encoding='utf-8'?>
                    <Workflow xmlns='urn:wexflow-schema' id='75' name='Workflow_Cron' description='Workflow_Cron'>
                        <Settings>
                        <Setting name='launchType' value='cron' />
	                    <Setting name='cronExpression' value='0/5 * * * * ?' /> <!-- Every 5 seconds. -->
                        <Setting name='enabled' value='{enabled.ToString().ToLower()}' />
                        </Settings>
                        <Tasks>
                        <Task id='1' name='FilesLoader' description='Loading files' enabled='true'>
                            <Setting name='file' value='C:\WexflowTesting\file1.txt' />
                        </Task>
	                    <Task id='2' name='Wait' description='Wait for 10 seconds...' enabled='false'>
			                    <Setting name='duration' value='00.00:00:10' />
		                </Task>
                        <Task id='3' name='FilesCopier' description='Copying files' enabled='true'>
                            <Setting name='selectFiles' value='1' />
                            <Setting name='destFolder' value='C:\WexflowTesting\Cron' />
                            <Setting name='overwrite' value='true' />
                        </Task>
                        </Tasks>
                    </Workflow>";
        }

        [TestInitialize]
        public async System.Threading.Tasks.Task TestInitialize()
        {
            Helper.DeleteFiles(CronFolder);
            await Helper.Run(); // Run Wexflow engine instance (cron)

            var wf = GetCronWorkflowXml(true);
            await Helper.SaveWorkflow(wf, true);
        }

        [TestCleanup]
        public async System.Threading.Tasks.Task TestCleanup()
        {
            var wf = GetCronWorkflowXml(false);
            await Helper.SaveWorkflow(wf, true);

            await Helper.Stop();
            Thread.Sleep(500);
            Helper.DeleteFiles(CronFolder);
        }

        [TestMethod]
        public void CronTest()
        {
            var files = WaitForFiles(CronFolder, expectedCount: 1, timeoutMs: 20_000);
            Assert.AreEqual(1, files.Length);
        }

        private static string[] WaitForFiles(string folder, int expectedCount, int timeoutMs)
        {
            var deadline = System.DateTime.UtcNow.AddMilliseconds(timeoutMs);
            string[] files;
            do
            {
                files = GetFiles(folder);
                if (files.Length >= expectedCount)
                {
                    return files;
                }
                Thread.Sleep(250);
            } while (System.DateTime.UtcNow < deadline);

            return files;
        }

        private static string[] GetFiles(string folder)
        {
            return Directory.GetFiles(folder, "*.txt");
        }
    }
}

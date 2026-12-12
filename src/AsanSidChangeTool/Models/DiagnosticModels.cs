using System;

namespace AsanSidChangeTool.Models
{
    public sealed class DiagnosticContext
    {
        public string OperationName { get; set; }
        public string StepContext { get; set; }
        public string ErrorSummary { get; set; }
        public string ToolVersion { get; set; }
        public string EngineVersion { get; set; }
        public string ComputerName { get; set; }
        public string OsSummary { get; set; }
        public string VendorModel { get; set; }
        public string BootMode { get; set; }
        public string ExtraDetails { get; set; }
        public Exception Exception { get; set; }

        public DiagnosticContext()
        {
            OperationName = "";
            StepContext = "";
            ErrorSummary = "";
            ToolVersion = SidToolConstants.ToolVersion;
            EngineVersion = "";
            ComputerName = "";
            OsSummary = "";
            VendorModel = "";
            BootMode = "";
            ExtraDetails = "";
        }
    }

    public sealed class DiagnosticReportSaveResult
    {
        public bool Success { get; set; }
        public string LogDirectory { get; set; }
        public string ExecutionLogPath { get; set; }
        public string ReportFilePath { get; set; }
        public string MaskedReportText { get; set; }
        public string SaveError { get; set; }

        public DiagnosticReportSaveResult()
        {
            LogDirectory = "";
            ExecutionLogPath = "";
            ReportFilePath = "";
            MaskedReportText = "";
            SaveError = "";
        }
    }
}

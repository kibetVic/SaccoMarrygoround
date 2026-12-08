using System;
using System.Collections.Generic;

namespace SACCOBlockChainSystem.Models.ViewModels
{

    public class GIGReportMemberDetail
    {
        public string MemberNo { get; set; }
        public string Names { get; set; }
        public string Sex { get; set; }
        public string PhoneNo { get; set; }
        public string IDNo { get; set; }
        public int? Age { get; set; }
        public string CIGCode { get; set; }
        public string CIGName { get; set; }
        public decimal ShareCapital { get; set; }
        public decimal ShareDeposits { get; set; }
        public decimal RegFee { get; set; }
        public decimal LoanAmt { get; set; }
        public decimal RecommendedLoanAmt { get; set; } 
    }

	public class GIGReportViewModel
	{
		public string CIGCode { get; set; }
		public string CIGName { get; set; }
		public string CompanyCode { get; set; }
		public string CompanyName { get; set; }
		public int TotalMembers { get; set; }
		public int MaleCount { get; set; }
		public int FemaleCount { get; set; }
		public int OtherCount { get; set; }
		public int YouthCount { get; set; }
		public decimal TotalShareCapital { get; set; }
		public decimal TotalShareDeposits { get; set; }
		public decimal TotalRegFee { get; set; }
		public decimal TotalLoans { get; set; }
		public List<GIGReportMemberDetail> Members { get; set; }
	}

	public class GIGReportIndexViewModel
	{
		public List<GIGReportViewModel> GIGs { get; set; }
		public DateTime StartDate { get; set; }
		public DateTime EndDate { get; set; }
		public bool HasData { get; set; }
		public string UserCompanyCode { get; set; }
		public string CompanyName { get; set; }
		public int TotalGIGs { get; set; }
		public int TotalGIGMembers { get; set; }
		public int TotalMaleMembers { get; set; }
		public int TotalFemaleMembers { get; set; }
		public int TotalYouthMembers { get; set; }
		public decimal TotalShareCapitalAllGIGs { get; set; }
		public decimal TotalShareDepositsAllGIGs { get; set; }
		public decimal TotalRegFeeAllGIGs { get; set; }
		public decimal TotalLoansAllGIGs { get; set; }
	}
    public class SingleCIGReportViewModel
    {
        public string CIGCode { get; set; } = string.Empty;
        public string CIGName { get; set; } = string.Empty;
        public string ContactPhone { get; set; } = string.Empty;
        public string ContactEmail { get; set; } = string.Empty;
        public string Chairperson { get; set; } = string.Empty;
        public DateTime StartDate { get; set; }
        public DateTime EndDate { get; set; }
        public string CompanyCode { get; set; } = string.Empty;
        public string CompanyName { get; set; } = string.Empty;
        public bool HasData { get; set; }
        public int TotalMembers { get; set; }
        public int MaleCount { get; set; }
        public int FemaleCount { get; set; }
        public int OtherCount { get; set; }
        public int YouthCount { get; set; }
        public decimal TotalShareCapital { get; set; }
        public decimal TotalShareDeposits { get; set; }
        public decimal TotalRegFee { get; set; }
        public decimal TotalLoans { get; set; }
        public List<GIGReportMemberDetail> Members { get; set; } = new();
    }

    public class CIGSearchResultDTO
    {
        public string GigCode { get; set; } = string.Empty;
        public string GigName { get; set; } = string.Empty;
        public string? ContactPhone { get; set; }
        public string? Chairperson { get; set; }
        public int? TotalMembers { get; set; }
    }

    // ============================================================
    // CIG SUMMARY LIST (all CIGs rolled up)
    // ============================================================

    /// <summary>
    /// One row per CIG in the summary list. Every money field is a SUM over
    /// the CIG's active members for the requested period.
    /// </summary>
    public class CIGSummaryRowViewModel
    {
        public string CIGCode { get; set; } = string.Empty;
        public string CIGName { get; set; } = string.Empty;
        public string? Chairperson { get; set; }
        public string? ContactPhone { get; set; }

        // Members
        public int TotalMembers { get; set; }
        public int MaleCount { get; set; }
        public int FemaleCount { get; set; }
        public int OtherCount { get; set; }
        public int YouthCount { get; set; }

        // Contributions (from Contribs, classified via Sharetypes)
        public decimal ShareCapital { get; set; }
        public decimal ShareDeposits { get; set; }
        public decimal RegistrationFees { get; set; }
        public decimal OtherContributions { get; set; }

        /// <summary>ShareCapital + ShareDeposits + RegistrationFees + OtherContributions</summary>
        public decimal TotalContributions { get; set; }

        // Loans
        /// <summary>Sum of Loans.LoanAmt for disbursed / active loans.</summary>
        public decimal LoansTaken { get; set; }

        /// <summary>Sum of Appraisal.AmtRecommended for approved-but-not-yet-disbursed (pipeline).</summary>
        public decimal RecommendedLoans { get; set; }

        /// <summary>Sum of outstanding balances on the disbursed loans.</summary>
        public decimal LoanOutstandingBalance { get; set; }

        // Computed per row
        public decimal AverageContributionPerMember =>
            TotalMembers > 0 ? Math.Round(TotalContributions / TotalMembers, 2) : 0m;

        public decimal AverageLoanPerMember =>
            TotalMembers > 0 ? Math.Round(LoansTaken / TotalMembers, 2) : 0m;

        public decimal LoansRepaid { get; set; }   
    }

    /// <summary>
    /// The page-level wrapper: rows + grand totals + period + company metadata.
    /// </summary>
    public class CIGSummaryListViewModel
    {
        public string CompanyCode { get; set; } = string.Empty;
        public string CompanyName { get; set; } = string.Empty;
        public DateTime StartDate { get; set; }
        public DateTime EndDate { get; set; }
        public bool HasData { get; set; }
        public string? PrintedBy { get; set; }
        public int TotalMembers { get; set; }
        public int TotalMale { get; set; }
        public int TotalFemale { get; set; }
        public int TotalOther { get; set; }
        public int TotalYouth { get; set; }
        public decimal TotalShareCapital { get; set; }
        public decimal TotalShareDeposits { get; set; }
        public decimal TotalRegistrationFees { get; set; }
        public decimal TotalOtherContributions { get; set; }
        public decimal TotalContributions { get; set; }
        public decimal TotalLoansTaken { get; set; }
        public decimal TotalLoansRepaid { get; set; }
        public decimal TotalRecommendedLoans { get; set; }
        public decimal TotalLoanOutstandingBalance { get; set; }
        public List<CIGSummaryRowViewModel> Rows { get; set; } = new();
        public int TotalCIGs => Rows.Count;
    }
    public class CorporateMembersReportViewModel
    {
        public string CompanyCode { get; set; } = null!;
        public string CompanyName { get; set; } = "SACCO BlockChain System";
        public DateTime ReportDate { get; set; } = DateTime.Now;
        public string PrintedBy { get; set; } = "System";

        public int TotalCorporates { get; set; }
        public int TotalSubMembers { get; set; }
        public int TotalMaleSubMembers { get; set; }
        public int TotalFemaleSubMembers { get; set; }
        public int TotalOtherSubMembers { get; set; }

        public bool HasData { get; set; }

        public List<CorporateGroup> Corporates { get; set; } = new();
    }

    public class CorporateGroup
    {
        public string MemberNo { get; set; } = null!;        // corporate's Members.MemberNo
        public string GroupName { get; set; } = null!;        // Surname
        public string? OtherNames { get; set; }
        public string? CertificateNo { get; set; }            // Members.Idno for corporate
        public string? KraPin { get; set; }
        public string? PhoneNo { get; set; }
        public string? Email { get; set; }
        public string? Station { get; set; }
        public string? Department { get; set; }
        public string? Chairperson { get; set; }              // from CIGs if available
        public DateTime? RegisteredDate { get; set; }
        public int Status { get; set; }
        public string StatusText { get; set; } = "Active";
        public string? BlockchainTxId { get; set; }

        public int TotalMembers { get; set; }
        public int MaleCount { get; set; }
        public int FemaleCount { get; set; }
        public int OtherCount { get; set; }

        public List<CorporateSubMember> Members { get; set; } = new();
    }

    public class CorporateSubMember
    {
        public int Id { get; set; }
        public string MemberNo { get; set; } = null!;         // corporate's MemberNo
        public string Surname { get; set; } = null!;
        public string OtherNames { get; set; } = null!;
        public string FullName => $"{Surname} {OtherNames}".Trim();
        public string? IdNo { get; set; }
        public string? Dob { get; set; }
        public string? Gender { get; set; }
        public string? Coopratecode { get; set; }
        public string? BlockchainTxId { get; set; }
        public DateTime? CreatedAt { get; set; }
    }
}
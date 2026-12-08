using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using SACCOBlockChainSystem.Data;
using SACCOBlockChainSystem.Models;
using SACCOBlockChainSystem.Models.ViewModels;

namespace SACCOBlockChainSystem.Services
{
    public interface ICountyReportService
    {
        // Contribution Reports
        Task<CountyReportViewModel> GetCountyReportAsync(string countyName, DateTime? startDate = null, DateTime? endDate = null);
        Task<List<CountyReportViewModel>> GetAllCountyReportsAsync(DateTime? startDate = null, DateTime? endDate = null);
        Task<CompanyContributionSummary> GetCompanyContributionSummaryAsync(string companyCode, DateTime? startDate = null, DateTime? endDate = null);
        Task<List<string>> GetAllCountiesAsync();

        Task<Company> GetCompanyByCodeAsync(string companyCode);

        // Loans Reports
        Task<CountyLoansReportViewModel> GetCountyLoansReportAsync(string countyName, DateTime? asAtDate = null);
        Task<List<CountyLoansReportViewModel>> GetAllCountyLoansReportsAsync(DateTime? asAtDate = null);
        Task<CountySaccoReportViewModel> GetCountySaccoReportAsync(string countyName, DateTime? startDate = null, DateTime? endDate = null);

        Task<CountySaccoReportViewModel> GetOptimizedCountySaccoReportAsync(string countyName, DateTime? endDate = null);
        Task<CountyReportViewModel> GetOptimizedCountyReportAsync(string countyName, DateTime? startDate = null, DateTime? endDate = null);
        Task<CountyLoansReportViewModel> GetOptimizedCountyLoansReportAsync(string countyName, DateTime? asAtDate = null);
    }

    public class CountyReportService : ICountyReportService
    {
        private readonly ApplicationDbContext _context;
        private readonly ILogger<CountyReportService> _logger;
        private readonly IMemoryCache _cache;

        public CountyReportService(ApplicationDbContext context, ILogger<CountyReportService> logger, IMemoryCache cache)
        {
            _context = context;
            _logger = logger;
            _cache = cache;
        }

        // ============================================================
        // CONTRIBUTION REPORT
        // ============================================================

        public async Task<CountyReportViewModel> GetCountyReportAsync(string countyName, DateTime? startDate = null, DateTime? endDate = null)
        {
            try
            {
                if (!startDate.HasValue)
                    startDate = DateTime.Now.AddMonths(-12);
                if (!endDate.HasValue)
                    endDate = DateTime.Now;

                // ============================================================
                // SQL: Get all companies in the county
                // SELECT CompanyCode, CompanyName FROM Companies 
                // WHERE County LIKE '%Bomet%' AND Project = 1
                // ============================================================
                var companies = await _context.Companies
                    .Where(c => c.County != null && c.County.ToLower().Contains(countyName.ToLower()))
                    .Select(c => new { c.CompanyCode, c.CompanyName })
                    .ToListAsync();

                if (!companies.Any())
                {
                    return new CountyReportViewModel
                    {
                        CountyName = countyName,
                        ReportDate = DateTime.Now,
                        StartDate = startDate,
                        EndDate = endDate,
                        TotalCompanies = 0,
                        TotalMembers = 0,
                        TotalContributions = 0,
                        CompanySummaries = new List<CompanyContributionSummary>()
                    };
                }

                var companyCodes = companies.Select(c => c.CompanyCode).ToList();

                // ============================================================
                // SQL: Get all members in these companies
                // SELECT MemberNo, Sex, CompanyCode FROM Members 
                // WHERE CompanyCode IN ('COMP001', 'COMP002', ...)
                // ============================================================
                var members = await _context.Members
                    .Where(m => companyCodes.Contains(m.CompanyCode))
                    .Select(m => new { m.MemberNo, m.Sex, m.CompanyCode, m.ShareCap, m.RegFee })
                    .ToListAsync();

                var memberNos = members.Select(m => m.MemberNo).ToList();

                // ============================================================
                // SQL: Get contributions from ContribShares table
                // SELECT MemberNo, CompanyCode, 
                //        SUM(ShareCapitalAmount) AS ShareCapital,
                //        SUM(DepositsAmount) AS Deposits,
                //        SUM(RegFeeAmount) AS RegFee
                // FROM ContribShares 
                // WHERE MemberNo IN (...) AND CompanyCode IN (...)
                // GROUP BY MemberNo, CompanyCode
                // ============================================================
                var contribSharesData = await _context.ContribShares
                    .Where(cs => memberNos.Contains(cs.MemberNo) && companyCodes.Contains(cs.CompanyCode))
                    .GroupBy(cs => new { cs.MemberNo, cs.CompanyCode })
                    .Select(g => new
                    {
                        g.Key.MemberNo,
                        g.Key.CompanyCode,
                        ShareCapital = g.Sum(cs => cs.ShareCapitalAmount ?? 0),
                        Deposits = g.Sum(cs => cs.DepositsAmount ?? 0),
                        RegFee = g.Sum(cs => cs.RegFeeAmount ?? 0)
                    })
                    .ToListAsync();

                // Build a lookup dictionary for contributions by company and member
                var contribLookup = contribSharesData
                    .GroupBy(x => x.CompanyCode)
                    .ToDictionary(
                        g => g.Key,
                        g => g.ToDictionary(x => x.MemberNo, x => new { x.ShareCapital, x.Deposits, x.RegFee })
                    );

                // Build company summaries
                var companySummaries = new List<CompanyContributionSummary>();

                foreach (var comp in companies)  // FIX: Changed from 'company' to 'comp' to avoid CS0136
                {
                    var companyMembers = members.Where(m => m.CompanyCode == comp.CompanyCode).ToList();

                    // FIX: Use proper type instead of dynamic
                    Dictionary<string, dynamic> companyContribs = null;
                    if (contribLookup.ContainsKey(comp.CompanyCode))
                    {
                        // Convert to dictionary with dynamic values
                        companyContribs = contribLookup[comp.CompanyCode]
                            .ToDictionary(
                                kvp => kvp.Key,
                                kvp => new { kvp.Value.ShareCapital, kvp.Value.Deposits, kvp.Value.RegFee } as dynamic
                            );
                    }
                    else
                    {
                        companyContribs = new Dictionary<string, dynamic>();
                    }

                    // Calculate totals per company
                    decimal totalShareCapital = 0;
                    decimal totalDeposits = 0;
                    decimal totalRegFees = 0;
                    decimal totalAll = 0;

                    // Gender breakdown
                    decimal femaleTotal = 0;
                    decimal maleTotal = 0;
                    decimal otherTotal = 0;
                    int femaleCount = 0;
                    int maleCount = 0;
                    int otherCount = 0;

                    foreach (var member in companyMembers)
                    {
                        var memberKey = member.MemberNo ?? "";
                        decimal shareCapital = 0;
                        decimal deposits = 0;
                        decimal regFee = 0;

                        if (companyContribs != null && companyContribs.ContainsKey(memberKey))
                        {
                            var contrib = companyContribs[memberKey];
                            shareCapital = contrib.ShareCapital;
                            deposits = contrib.Deposits;
                            regFee = contrib.RegFee;
                        }

                        var total = shareCapital + deposits + regFee;
                        totalShareCapital += shareCapital;
                        totalDeposits += deposits;
                        totalRegFees += regFee;
                        totalAll += total;

                        // Gender breakdown
                        var gender = NormalizeGender(member.Sex);
                        if (gender == "FEMALE")
                        {
                            femaleTotal += total;
                            femaleCount++;
                        }
                        else if (gender == "MALE")
                        {
                            maleTotal += total;
                            maleCount++;
                        }
                        else
                        {
                            otherTotal += total;
                            otherCount++;
                        }
                    }

                    companySummaries.Add(new CompanyContributionSummary
                    {
                        CompanyCode = comp.CompanyCode,
                        CompanyName = comp.CompanyName ?? comp.CompanyCode,
                        MemberCount = companyMembers.Count,
                        TotalContributions = totalAll,
                        TotalShareCapital = totalShareCapital,
                        TotalDeposits = totalDeposits,
                        TotalRegistrationFees = totalRegFees,
                        AverageContributionPerMember = companyMembers.Any() ? totalAll / companyMembers.Count : 0,
                        FemaleContributions = femaleTotal,
                        MaleContributions = maleTotal,
                        OtherContributions = otherTotal,
                        FemaleCount = femaleCount,
                        MaleCount = maleCount,
                        OtherCount = otherCount,
                        WomenPercentage = totalAll > 0 ? (femaleTotal / totalAll) * 100 : 0,
                        MenPercentage = totalAll > 0 ? (maleTotal / totalAll) * 100 : 0,
                        OtherPercentage = totalAll > 0 ? (otherTotal / totalAll) * 100 : 0,
                        PercentageOfTotal = 0
                    });
                }

                // Calculate totals
                var totalContributions = companySummaries.Sum(c => c.TotalContributions);
                var totalMembers = members.Count;
                var totalCompanies = companies.Count;

                // Calculate percentages
                foreach (var summary in companySummaries)
                {
                    summary.PercentageOfTotal = totalContributions > 0
                        ? (summary.TotalContributions / totalContributions) * 100
                        : 0;
                }

                // Build gender summary
                var genderSummary = new GenderContributionSummary
                {
                    FemaleTotal = companySummaries.Sum(c => c.FemaleContributions),
                    MaleTotal = companySummaries.Sum(c => c.MaleContributions),
                    OtherTotal = companySummaries.Sum(c => c.OtherContributions),
                    FemaleCount = companySummaries.Sum(c => c.FemaleCount),
                    MaleCount = companySummaries.Sum(c => c.MaleCount),
                    OtherCount = companySummaries.Sum(c => c.OtherCount)
                };

                var totalGenderContrib = genderSummary.FemaleTotal + genderSummary.MaleTotal + genderSummary.OtherTotal;
                genderSummary.FemalePercentage = totalGenderContrib > 0 ? (genderSummary.FemaleTotal / totalGenderContrib) * 100 : 0;
                genderSummary.MalePercentage = totalGenderContrib > 0 ? (genderSummary.MaleTotal / totalGenderContrib) * 100 : 0;
                genderSummary.OtherPercentage = totalGenderContrib > 0 ? (genderSummary.OtherTotal / totalGenderContrib) * 100 : 0;

                return new CountyReportViewModel
                {
                    CountyName = countyName,
                    ReportDate = DateTime.Now,
                    StartDate = startDate,
                    EndDate = endDate,
                    TotalCompanies = totalCompanies,
                    TotalMembers = totalMembers,
                    TotalContributions = totalContributions,
                    TotalShareCapital = companySummaries.Sum(c => c.TotalShareCapital),
                    TotalDeposits = companySummaries.Sum(c => c.TotalDeposits),
                    TotalRegistrationFees = companySummaries.Sum(c => c.TotalRegistrationFees),
                    CompanySummaries = companySummaries.OrderByDescending(c => c.TotalContributions).ToList(),
                    GenderSummary = genderSummary
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error generating county report for {countyName}");
                throw;
            }
        }

        public async Task<List<CountyReportViewModel>> GetAllCountyReportsAsync(DateTime? startDate = null, DateTime? endDate = null)
        {
            try
            {
                var counties = await _context.Companies
                    .Where(c => c.County != null && c.County != "")
                    .Select(c => c.County)
                    .Distinct()
                    .ToListAsync();

                var reports = new List<CountyReportViewModel>();

                foreach (var county in counties)
                {
                    var report = await GetCountyReportAsync(county, startDate, endDate);
                    reports.Add(report);
                }

                return reports.OrderBy(r => r.CountyName).ToList();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating all county reports");
                throw;
            }
        }

        public async Task<CompanyContributionSummary> GetCompanyContributionSummaryAsync(string companyCode, DateTime? startDate = null, DateTime? endDate = null)
        {
            try
            {
                var company = await _context.Companies
                    .FirstOrDefaultAsync(c => c.CompanyCode == companyCode);

                if (company == null)
                    return null;

                var members = await _context.Members
                    .Where(m => m.CompanyCode == companyCode)
                    .ToListAsync();

                var memberNos = members.Select(m => m.MemberNo).ToList();

                var contribShares = await _context.ContribShares
                    .Where(cs => memberNos.Contains(cs.MemberNo) && cs.CompanyCode == companyCode)
                    .GroupBy(cs => cs.MemberNo)
                    .Select(g => new
                    {
                        MemberNo = g.Key,
                        ShareCapital = g.Sum(cs => cs.ShareCapitalAmount ?? 0),
                        Deposits = g.Sum(cs => cs.DepositsAmount ?? 0),
                        RegFee = g.Sum(cs => cs.RegFeeAmount ?? 0)
                    })
                    .ToListAsync();

                var contribDict = contribShares.ToDictionary(x => x.MemberNo);

                decimal totalAll = 0;
                decimal femaleTotal = 0;
                decimal maleTotal = 0;
                decimal otherTotal = 0;
                int femaleCount = 0;
                int maleCount = 0;
                int otherCount = 0;

                foreach (var member in members)
                {
                    decimal shareCapital = 0;
                    decimal deposits = 0;
                    decimal regFee = 0;

                    if (contribDict.ContainsKey(member.MemberNo))
                    {
                        var c = contribDict[member.MemberNo];
                        shareCapital = c.ShareCapital;
                        deposits = c.Deposits;
                        regFee = c.RegFee;
                    }

                    var total = shareCapital + deposits + regFee;
                    totalAll += total;

                    var gender = NormalizeGender(member.Sex);
                    if (gender == "FEMALE")
                    {
                        femaleTotal += total;
                        femaleCount++;
                    }
                    else if (gender == "MALE")
                    {
                        maleTotal += total;
                        maleCount++;
                    }
                    else
                    {
                        otherTotal += total;
                        otherCount++;
                    }
                }

                return new CompanyContributionSummary
                {
                    CompanyCode = companyCode,
                    CompanyName = company.CompanyName ?? companyCode,
                    MemberCount = members.Count,
                    TotalContributions = totalAll,
                    TotalShareCapital = contribShares.Sum(c => c.ShareCapital),
                    TotalDeposits = contribShares.Sum(c => c.Deposits),
                    TotalRegistrationFees = contribShares.Sum(c => c.RegFee),
                    AverageContributionPerMember = members.Any() ? totalAll / members.Count : 0,
                    FemaleContributions = femaleTotal,
                    MaleContributions = maleTotal,
                    OtherContributions = otherTotal,
                    FemaleCount = femaleCount,
                    MaleCount = maleCount,
                    OtherCount = otherCount,
                    PercentageOfTotal = 0
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error getting company contribution summary for {companyCode}");
                throw;
            }
        }

        public async Task<List<string>> GetAllCountiesAsync()
        {
            try
            {
                return await _context.Companies
                    .Where(c => c.County != null && c.County != "")
                    .Select(c => c.County)
                    .Distinct()
                    .OrderBy(c => c)
                    .ToListAsync();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting all counties");
                return new List<string>();
            }
        }

        public async Task<Company> GetCompanyByCodeAsync(string companyCode)
        {
            try
            {
                return await _context.Companies
                    .FirstOrDefaultAsync(c => c.CompanyCode == companyCode);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error getting company by code: {companyCode}");
                return null;
            }
        }

        private string NormalizeGender(string gender)
        {
            if (string.IsNullOrEmpty(gender))
                return "OTHERS";

            var normalized = gender.ToUpper().Trim();
            if (normalized == "M" || normalized == "MALE")
                return "MALE";
            if (normalized == "F" || normalized == "FEMALE")
                return "FEMALE";
            return "OTHERS";
        }


        // ============================================================
        // COUNTY LOANS REPORT
        // ============================================================

        public async Task<CountyLoansReportViewModel> GetCountyLoansReportAsync(string countyName, DateTime? asAtDate = null)
        {
            try
            {
                if (!asAtDate.HasValue)
                    asAtDate = DateTime.Now.Date;

                // Get all companies in the county
                var companies = await _context.Companies
                    .Where(c => c.County != null && c.County.ToLower().Contains(countyName.ToLower()))
                    .Select(c => new { c.CompanyCode, c.CompanyName })
                    .ToListAsync();

                if (!companies.Any())
                {
                    return new CountyLoansReportViewModel
                    {
                        CountyName = countyName,
                        ReportDate = DateTime.Now,
                        AsAtDate = asAtDate,
                        TotalCompanies = 0,
                        SaccoSummaries = new List<SaccoLoanSummary>()
                    };
                }

                var saccoSummaries = new List<SaccoLoanSummary>();

                // Track county totals
                decimal grandTotalBalance = 0;
                decimal grandTotalArrears30 = 0;
                decimal grandTotalArrears60 = 0;
                decimal grandTotalArrears90 = 0;
                int grandTotalLoansCount = 0;
                int grandTotalLoaneesCount = 0;
                decimal grandTotalLoansPaid = 0;
                decimal grandTotalInterest = 0;
                decimal grandTotalPenalty = 0;
                decimal grandTotalLoanAmount = 0;

                foreach (var company in companies)
                {
                    var summary = await GetSaccoLoanSummaryOptimizedAsync(company.CompanyCode, asAtDate.Value);
                    saccoSummaries.Add(summary);

                    // Accumulate county totals
                    grandTotalBalance += summary.TotalLoanBalance;
                    grandTotalArrears30 += summary.TotalArrears30;
                    grandTotalArrears60 += summary.TotalArrears60;
                    grandTotalArrears90 += summary.TotalArrears90;
                    grandTotalLoansCount += summary.NumberOfLoans;
                    grandTotalLoaneesCount += summary.NumberOfLoanees;
                    grandTotalLoansPaid += summary.TotalLoansPaid;
                    grandTotalInterest += summary.TotalInterestFromLoans;
                    grandTotalPenalty += summary.TotalPenaltyAmount;
                    grandTotalLoanAmount += summary.TotalLoanAmount;
                }

                // Calculate PAR percentages
                decimal overallPAR30 = grandTotalBalance > 0 ? (grandTotalArrears30 / grandTotalBalance) * 100 : 0;
                decimal overallPAR60 = grandTotalBalance > 0 ? (grandTotalArrears60 / grandTotalBalance) * 100 : 0;
                decimal overallPAR90 = grandTotalBalance > 0 ? (grandTotalArrears90 / grandTotalBalance) * 100 : 0;
                decimal overallAmountPastDueRate = grandTotalBalance > 0 ? (grandTotalArrears30 / grandTotalBalance) * 100 : 0;

                // Calculate percentages for each company
                foreach (var summary in saccoSummaries)
                {
                    summary.PercentageOfTotal = grandTotalBalance > 0
                        ? (summary.TotalLoanBalance / grandTotalBalance) * 100
                        : 0;
                }

                return new CountyLoansReportViewModel
                {
                    CountyName = countyName,
                    ReportDate = DateTime.Now,
                    AsAtDate = asAtDate,
                    TotalCompanies = companies.Count,
                    TotalLoans = grandTotalLoansCount,
                    TotalLoanees = grandTotalLoaneesCount,           // NEW
                    TotalLoanAmount = grandTotalLoanAmount,           // NEW
                    TotalInterestFromLoans = grandTotalInterest,      // NEW
                    TotalPenaltyAmount = grandTotalPenalty,           // NEW
                    TotalLoanBalance = grandTotalBalance,
                    TotalLoansPaid = grandTotalLoansPaid,
                    OverallAmountPastDueRate = overallAmountPastDueRate,
                    OverallPAR30 = overallPAR30,
                    OverallPAR60 = overallPAR60,
                    OverallPAR90 = overallPAR90,
                    SaccoSummaries = saccoSummaries.OrderByDescending(s => s.TotalLoanBalance).ToList()
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error generating county loans report for {countyName}");
                throw;
            }
        }

        /// <summary>
        /// Optimized method to get SACCO loan summary with new columns
        /// </summary>
        private async Task<SaccoLoanSummary> GetSaccoLoanSummaryOptimizedAsync(string companyCode, DateTime asAtDate)
        {
            try
            {
                // ============================================================
                // STEP 1: Get ALL loans for this company
                // ============================================================
                var loans = await _context.Loans
                    .Where(l => l.CompanyCode == companyCode)
                    .Select(l => new
                    {
                        l.LoanNo,
                        l.MemberNo,
                        l.LoanAmt,
                        l.Aamount,
                        l.AuditTime,
                        l.ApplicDate,
                        l.CompanyCode,
                        l.Status,
                        l.LoanCode,
                        l.Interest
                    })
                    .ToListAsync();

                int numberOfLoans = loans.Count;

                if (numberOfLoans == 0)
                {
                    // FIX: Renamed 'company' to 'companyInfo' to avoid CS0136
                    var companyInfo = await _context.Companies
                        .FirstOrDefaultAsync(c => c.CompanyCode == companyCode);

                    return new SaccoLoanSummary
                    {
                        CompanyCode = companyCode,
                        CompanyName = companyInfo?.CompanyName ?? companyCode,
                        LoanProductNo = "N/A",
                        LoanProductName = "N/A",
                        NumberOfLoans = 0,
                        NumberOfLoanees = 0,
                        TotalLoanAmount = 0,
                        TotalLoanBalance = 0,
                        TotalInterestFromLoans = 0,
                        TotalPenaltyAmount = 0,
                        AmountPastDueRate = 0,
                        PAR30 = 0,
                        PAR60 = 0,
                        PAR90 = 0,
                        LoansInArrears30 = 0,
                        LoansInArrears60 = 0,
                        LoansInArrears90 = 0,
                        TotalArrears30 = 0,
                        TotalArrears60 = 0,
                        TotalArrears90 = 0,
                        TotalLoansPaid = 0,
                        PortfolioHealth = "No Loans"
                    };
                }

                var loanNos = loans.Select(l => l.LoanNo).ToList();
                var memberNos = loans.Select(l => l.MemberNo).Distinct().ToList();

                // ============================================================
                // STEP 2: Get loan product information
                // ============================================================
                var loanCodes = loans.Where(l => l.LoanCode != null).Select(l => l.LoanCode).Distinct().ToList();
                var loanTypes = await _context.Loantypes
                    .Where(lt => loanCodes.Contains(lt.LoanCode) && lt.CompanyCode == companyCode)
                    .Select(lt => new { lt.LoanCode, lt.LoanType1, lt.GracePeriod, lt.RepayPeriod, lt.Interest, lt.Penalty, lt.Repaymethod })
                    .ToDictionaryAsync(lt => lt.LoanCode, lt => new { lt.LoanType1, lt.GracePeriod, lt.RepayPeriod, lt.Interest, lt.Penalty, lt.Repaymethod });

                // ============================================================
                // STEP 3: Get loan balances from Loanbal
                // ============================================================
                var loanBalances = await _context.Loanbal
                    .Where(lb => loanNos.Contains(lb.LoanNo) && lb.Companycode == companyCode)
                    .Select(lb => new { lb.LoanNo, lb.Balance, lb.LastDate, lb.IntrOwed, lb.Penalty })
                    .ToDictionaryAsync(lb => lb.LoanNo, lb => new { lb.Balance, lb.LastDate, lb.IntrOwed, lb.Penalty });

                // ============================================================
                // STEP 4: Get loan disbursement dates from Cheques
                // ============================================================
                var loanDisbursements = await _context.Cheques
                    .Where(c => loanNos.Contains(c.LoanNo) && c.CompanyCode == companyCode && c.Amount > 0)
                    .Select(c => new { c.LoanNo, c.DateIssued, c.Amount })
                    .ToDictionaryAsync(c => c.LoanNo, c => new { c.DateIssued, c.Amount });

                // ============================================================
                // STEP 5: Get repayments
                // ============================================================
                var latestRepayments = await _context.Repay
                    .Where(r => loanNos.Contains(r.LoanNo) && r.CompanyCode == companyCode && r.Principal > 0)
                    .GroupBy(r => r.LoanNo)
                    .Select(g => new
                    {
                        LoanNo = g.Key,
                        LastDateReceived = g.Max(r => r.DateReceived),
                        TotalPrincipal = g.Sum(r => r.Principal ?? 0),
                        TotalAmount = g.Sum(r => r.Amount ?? 0),
                        TotalInterest = g.Sum(r => r.Interest ?? 0),
                        TotalPenalty = g.Sum(r => r.Penalty ?? 0)
                    })
                    .ToDictionaryAsync(r => r.LoanNo, r => new { r.LastDateReceived, r.TotalPrincipal, r.TotalAmount, r.TotalInterest, r.TotalPenalty });

                // ============================================================
                // STEP 6: Get distinct loanees (members with loans)
                // ============================================================
                var distinctLoanees = await _context.Loans
                    .Where(l => l.CompanyCode == companyCode)
                    .Select(l => l.MemberNo)
                    .Distinct()
                    .CountAsync();

                // ============================================================
                // STEP 7: Calculate metrics for each loan
                // ============================================================
                decimal totalBalance = 0;
                decimal totalArrears30 = 0;
                decimal totalArrears60 = 0;
                decimal totalArrears90 = 0;
                int loansInArrears30 = 0;
                int loansInArrears60 = 0;
                int loansInArrears90 = 0;
                decimal totalLoansPaid = 0;
                decimal totalInterest = 0;
                decimal totalPenalty = 0;
                decimal totalLoanAmount = 0;

                // Get first loan for product info (assuming same product per company)
                string loanProductNo = "N/A";
                string loanProductName = "N/A";
                var firstLoan = loans.FirstOrDefault();
                if (firstLoan != null && firstLoan.LoanCode != null && loanTypes.ContainsKey(firstLoan.LoanCode))
                {
                    loanProductNo = firstLoan.LoanCode;
                    loanProductName = loanTypes[firstLoan.LoanCode].LoanType1 ?? firstLoan.LoanCode;
                }

                foreach (var loan in loans)
                {
                    decimal balance = 0;
                    DateTime? lastPaymentDate = null;
                    DateTime? disbursementDate = null;
                    decimal loanAmount = loan.LoanAmt ?? loan.Aamount ?? 0;
                    totalLoanAmount += loanAmount;

                    // Get balance from Loanbal
                    if (loanBalances.ContainsKey(loan.LoanNo))
                    {
                        balance = loanBalances[loan.LoanNo].Balance;
                        var lastDateFromBal = loanBalances[loan.LoanNo].LastDate;
                        if (lastDateFromBal != DateTime.MinValue)
                            lastPaymentDate = lastDateFromBal;

                        totalInterest += loanBalances[loan.LoanNo].IntrOwed;
                        totalPenalty += loanBalances[loan.LoanNo].Penalty;
                    }
                    else
                    {
                        balance = loanAmount;
                    }

                    // Get disbursement date
                    if (loanDisbursements.ContainsKey(loan.LoanNo))
                    {
                        disbursementDate = loanDisbursements[loan.LoanNo].DateIssued;
                    }
                    else
                    {
                        disbursementDate = loan.AuditTime;
                    }

                    // Get last payment date from repayments
                    if (latestRepayments.ContainsKey(loan.LoanNo))
                    {
                        var repay = latestRepayments[loan.LoanNo];
                        lastPaymentDate = repay.LastDateReceived ?? lastPaymentDate;
                        totalLoansPaid += repay.TotalPrincipal;
                    }

                    // Get grace period from loan type
                    int gracePeriod = 0;
                    if (loan.LoanCode != null && loanTypes.ContainsKey(loan.LoanCode))
                    {
                        gracePeriod = loanTypes[loan.LoanCode].GracePeriod;
                    }

                    // Calculate days in arrears
                    int daysInArrears = CalculateDaysInArrearsWithGracePeriod(
                        asAtDate,
                        lastPaymentDate,
                        disbursementDate ?? loan.AuditTime,
                        gracePeriod
                    );

                    // Add to totals only if balance > 0
                    if (balance > 0)
                    {
                        totalBalance += balance;

                        if (daysInArrears > 30)
                        {
                            totalArrears30 += balance;
                            loansInArrears30++;
                        }
                        if (daysInArrears > 60)
                        {
                            totalArrears60 += balance;
                            loansInArrears60++;
                        }
                        if (daysInArrears > 90)
                        {
                            totalArrears90 += balance;
                            loansInArrears90++;
                        }
                    }
                }

                // Calculate PAR percentages
                decimal par30 = totalBalance > 0 ? (totalArrears30 / totalBalance) * 100 : 0;
                decimal par60 = totalBalance > 0 ? (totalArrears60 / totalBalance) * 100 : 0;
                decimal par90 = totalBalance > 0 ? (totalArrears90 / totalBalance) * 100 : 0;
                decimal amountPastDueRate = totalBalance > 0 ? (totalArrears30 / totalBalance) * 100 : 0;

                // FIX: Renamed 'company' to 'saccoCompany' to avoid CS0136
                var saccoCompany = await _context.Companies
                    .FirstOrDefaultAsync(c => c.CompanyCode == companyCode);

                return new SaccoLoanSummary
                {
                    CompanyCode = companyCode,
                    CompanyName = saccoCompany?.CompanyName ?? companyCode,
                    LoanProductNo = loanProductNo,
                    LoanProductName = loanProductName,
                    NumberOfLoans = numberOfLoans,
                    NumberOfLoanees = distinctLoanees,
                    TotalLoanAmount = totalLoanAmount,
                    TotalLoanBalance = totalBalance,
                    TotalInterestFromLoans = totalInterest,
                    TotalPenaltyAmount = totalPenalty,
                    AmountPastDueRate = amountPastDueRate,
                    PAR30 = par30,
                    PAR60 = par60,
                    PAR90 = par90,
                    LoansInArrears30 = loansInArrears30,
                    LoansInArrears60 = loansInArrears60,
                    LoansInArrears90 = loansInArrears90,
                    TotalArrears30 = totalArrears30,
                    TotalArrears60 = totalArrears60,
                    TotalArrears90 = totalArrears90,
                    TotalLoansPaid = totalLoansPaid,
                    PortfolioHealth = GetPortfolioHealth(par30)
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error getting SACCO loan summary for {companyCode}");
                throw;
            }
        }

        /// <summary>
        /// Calculate days in arrears with grace period consideration
        /// </summary>
        private int CalculateDaysInArrearsWithGracePeriod(DateTime asAtDate, DateTime? lastPaymentDate, DateTime loanDisbursementDate, int gracePeriod)
        {
            if (lastPaymentDate.HasValue && lastPaymentDate.Value != DateTime.MinValue)
            {
                var nextDueDate = lastPaymentDate.Value.AddMonths(1);
                if (asAtDate > nextDueDate)
                {
                    var daysOverdue = (asAtDate - nextDueDate).Days;
                    return daysOverdue > gracePeriod ? daysOverdue - gracePeriod : 0;
                }
                return 0;
            }
            else
            {
                DateTime firstDueDate = loanDisbursementDate.AddMonths(1);
                if (asAtDate > firstDueDate)
                {
                    var daysOverdue = (asAtDate - firstDueDate).Days;
                    return daysOverdue > gracePeriod ? daysOverdue - gracePeriod : 0;
                }
                return 0;
            }
        }

        public async Task<List<CountyLoansReportViewModel>> GetAllCountyLoansReportsAsync(DateTime? asAtDate = null)
        {
            try
            {
                if (!asAtDate.HasValue)
                    asAtDate = DateTime.Now.Date;

                var counties = await _context.Companies
                    .Where(c => c.County != null && c.County != "")
                    .Select(c => c.County)
                    .Distinct()
                    .OrderBy(c => c)
                    .ToListAsync();

                var reports = new List<CountyLoansReportViewModel>();

                foreach (var county in counties)
                {
                    var report = await GetCountyLoansReportAsync(county, asAtDate);
                    reports.Add(report);
                }

                return reports;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating all county loans reports");
                throw;
            }
        }

        private string GetPortfolioHealth(decimal parPercent)
        {
            if (parPercent < 5) return "Excellent";
            if (parPercent < 10) return "Good";
            if (parPercent < 20) return "Fair";
            return "At Risk";
        }



        // ============================================================
        // COUNTY SACCO REPORT - Enhanced with all required metrics
        // ============================================================

        public async Task<CountySaccoReportViewModel> GetCountySaccoReportAsync(string countyName, DateTime? startDate = null, DateTime? endDate = null)
        {
            try
            {
                if (!startDate.HasValue)
                    startDate = DateTime.Now.AddMonths(-12);
                if (!endDate.HasValue)
                    endDate = DateTime.Now;

                // Get all companies in the county
                var companies = await _context.Companies
                    .Where(c => c.County != null && c.County.ToLower().Contains(countyName.ToLower()))
                    .Select(c => new { c.CompanyCode, c.CompanyName, c.SubCounty, c.Ward })
                    .ToListAsync();

                if (!companies.Any())
                {
                    return new CountySaccoReportViewModel
                    {
                        CountyName = countyName,
                        ReportDate = DateTime.Now,
                        StartDate = startDate,
                        EndDate = endDate,
                        TotalCompanies = 0,
                        SaccoSummaries = new List<SaccoReportSummary>()
                    };
                }

                var companyCodes = companies.Select(c => c.CompanyCode).ToList();
                var saccoSummaries = new List<SaccoReportSummary>();

                // Track county totals
                int countyTotalMembers = 0;
                int countyTotalMale = 0;
                int countyTotalFemale = 0;
                int countyTotalOthers = 0;
                int countyTotalActive = 0;
                int countyTotalInactive = 0;
                decimal countyTotalInclusionGrants = 0;
                decimal countyTotalMatchingGrants = 0;
                decimal countyTotalProfitLoss = 0;
                decimal countyTotalAssets = 0;

                foreach (var company in companies)
                {
                    var summary = await GetSaccoReportSummaryAsync(company.CompanyCode, startDate.Value, endDate.Value);
                    saccoSummaries.Add(summary);

                    // Accumulate county totals
                    countyTotalMembers += summary.TotalMembers;
                    countyTotalMale += summary.MaleCount;
                    countyTotalFemale += summary.FemaleCount;
                    countyTotalOthers += summary.OthersCount;
                    countyTotalActive += summary.ActiveCount;
                    countyTotalInactive += summary.InactiveCount;
                    countyTotalInclusionGrants += summary.InclusionGrant;
                    countyTotalMatchingGrants += summary.MatchingGrant;
                    countyTotalProfitLoss += summary.ProfitLoss;
                    countyTotalAssets += summary.TotalAssets;
                }

                // Calculate percentages for each SACCO
                foreach (var summary in saccoSummaries)
                {
                    summary.PercentageOfTotalMembers = countyTotalMembers > 0
                        ? (decimal)summary.TotalMembers / countyTotalMembers * 100
                        : 0;
                    summary.PercentageOfTotalAssets = countyTotalAssets > 0
                        ? summary.TotalAssets / countyTotalAssets * 100
                        : 0;
                }

                return new CountySaccoReportViewModel
                {
                    CountyName = countyName,
                    ReportDate = DateTime.Now,
                    StartDate = startDate,
                    EndDate = endDate,
                    TotalCompanies = companies.Count,
                    TotalMembers = countyTotalMembers,
                    TotalMale = countyTotalMale,
                    TotalFemale = countyTotalFemale,
                    TotalOthers = countyTotalOthers,
                    TotalActive = countyTotalActive,
                    TotalInactive = countyTotalInactive,
                    TotalInclusionGrants = countyTotalInclusionGrants,
                    TotalMatchingGrants = countyTotalMatchingGrants,
                    TotalProfitLoss = countyTotalProfitLoss,
                    TotalAssets = countyTotalAssets,
                    SaccoSummaries = saccoSummaries.OrderByDescending(s => s.TotalMembers).ToList()
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error generating county SACCO report for {countyName}");
                throw;
            }
        }

        /// <summary>
        /// Get detailed report summary for a single SACCO
        /// </summary>
        private async Task<SaccoReportSummary> GetSaccoReportSummaryAsync(string companyCode, DateTime startDate, DateTime endDate)
        {
            try
            {
                // Get company details
                var company = await _context.Companies
                    .FirstOrDefaultAsync(c => c.CompanyCode == companyCode);

                if (company == null)
                {
                    return new SaccoReportSummary
                    {
                        CompanyCode = companyCode,
                        CompanyName = companyCode
                    };
                }

                // ============================================================
                // 1. MEMBER STATISTICS
                // ============================================================
                var members = await _context.Members
                    .Where(m => m.CompanyCode == companyCode)
                    .Select(m => new { m.MemberNo, m.Sex })
                    .ToListAsync();

                var memberNos = members.Select(m => m.MemberNo).ToList();

                // Get active status (3+ consecutive months of deposits)
                var depositData = await _context.ContribShares
                    .Where(cs => memberNos.Contains(cs.MemberNo)
                                 && cs.CompanyCode == companyCode
                                 && cs.DepositsAmount.HasValue
                                 && cs.DepositsAmount.Value > 0)
                    .Select(cs => new { cs.MemberNo, cs.ContrDate })
                    .ToListAsync();

                // Group deposit dates by member
                var memberDeposits = depositData
                    .Where(d => d.ContrDate.HasValue && d.ContrDate.Value != DateTime.MinValue)
                    .GroupBy(d => d.MemberNo)
                    .ToDictionary(
                        g => g.Key,
                        g => g.Select(d => d.ContrDate.Value).ToList()
                    );

                var activeMemberNos = new HashSet<string>();
                var inactiveMemberNos = new HashSet<string>();

                foreach (var member in members)
                {
                    if (memberDeposits.TryGetValue(member.MemberNo, out var depositDates))
                    {
                        if (IsMemberActive(depositDates))
                            activeMemberNos.Add(member.MemberNo);
                        else
                            inactiveMemberNos.Add(member.MemberNo);
                    }
                    else
                    {
                        inactiveMemberNos.Add(member.MemberNo);
                    }
                }

                // Gender counts
                int maleCount = members.Count(m => NormalizeGender(m.Sex) == "MALE");
                int femaleCount = members.Count(m => NormalizeGender(m.Sex) == "FEMALE");
                int othersCount = members.Count(m => NormalizeGender(m.Sex) == "OTHERS");

                // ============================================================
                // 2. FINANCIAL METRICS
                // ============================================================

                // Inclusion Grant and Matching Grant from Gltransactions
                var grants = await _context.Gltransactions
                    .Where(g => g.CompanyCode == companyCode
                                && g.TransDate >= startDate
                                && g.TransDate <= endDate)
                    .ToListAsync();

                decimal inclusionGrant = grants
                    .Where(g => g.TransDescript != null
                                && g.TransDescript.ToLower().Contains("inclusion grant"))
                    .Sum(g => g.Amount);

                decimal matchingGrant = grants
                    .Where(g => g.TransDescript != null
                                && g.TransDescript.ToLower().Contains("matching grant"))
                    .Sum(g => g.Amount);

                // ============================================================
                // 3. PROFIT/LOSS
                // ============================================================
                var (profitLoss, _) = await CalculateProfitLossForCompanyAsync(companyCode, startDate, endDate);

                // ============================================================
                // 4. TOTAL ASSETS
                // ============================================================
                decimal totalAssets = await CalculateTotalAssetsForCompanyAsync(companyCode, endDate);

                return new SaccoReportSummary
                {
                    CompanyCode = company.CompanyCode,
                    CompanyName = company.CompanyName ?? company.CompanyCode,
                    SubCounty = company.SubCounty ?? "N/A",
                    Ward = company.Ward ?? "N/A",
                    CSRegNO = company.CSRegNO ?? "N/A",
                    TotalMembers = members.Count,
                    MaleCount = maleCount,
                    FemaleCount = femaleCount,
                    OthersCount = othersCount,
                    ActiveCount = activeMemberNos.Count,
                    InactiveCount = inactiveMemberNos.Count,
                    InclusionGrant = inclusionGrant,
                    MatchingGrant = matchingGrant,
                    ProfitLoss = profitLoss,
                    TotalAssets = totalAssets,
                    PercentageOfTotalMembers = 0, // Will be calculated by caller
                    PercentageOfTotalAssets = 0
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error getting SACCO report summary for {companyCode}");
                throw;
            }
        }

        /// <summary>
        /// Calculate Profit/Loss for a company using Gltransaction table
        /// </summary>
        private async Task<(decimal ProfitLoss, decimal LastMonthProfitLoss)> CalculateProfitLossForCompanyAsync(string companyCode, DateTime startDate, DateTime endDate)
        {
            try
            {
                // Get income accounts
                var incomeAccounts = await _context.GlSetup
                    .Where(g => g.Glacctype == "INCOME" || g.Glacctype == "REVENUE" || g.GlAccMainGroup == "INCOME")
                    .Select(g => g.AccNo)
                    .ToListAsync();

                // Get expense accounts
                var expenseAccounts = await _context.GlSetup
                    .Where(g => g.Glacctype == "EXPENSE" || g.Glacctype == "COST" || g.GlAccMainGroup == "EXPENSE")
                    .Select(g => g.AccNo)
                    .ToListAsync();

                // Get transactions for the period
                var transactions = await _context.Gltransactions
                    .Where(g => g.CompanyCode == companyCode
                                && g.TransDate >= startDate
                                && g.TransDate <= endDate)
                    .ToListAsync();

                decimal totalIncome = 0;
                decimal totalExpenses = 0;

                foreach (var transaction in transactions)
                {
                    // Income: when amount is credited to income account
                    if (incomeAccounts.Contains(transaction.CrAccNo))
                    {
                        totalIncome += transaction.Amount;
                    }
                    // Expense: when amount is debited to expense account
                    else if (expenseAccounts.Contains(transaction.DrAccNo))
                    {
                        totalExpenses += transaction.Amount;
                    }
                }

                decimal profitLoss = totalIncome - totalExpenses;

                // Also calculate last month for comparison
                var lastMonthStart = startDate.AddMonths(-1);
                var lastMonthEnd = startDate.AddDays(-1);

                var lastMonthTransactions = await _context.Gltransactions
                    .Where(g => g.CompanyCode == companyCode
                                && g.TransDate >= lastMonthStart
                                && g.TransDate <= lastMonthEnd)
                    .ToListAsync();

                decimal lastMonthIncome = 0;
                decimal lastMonthExpenses = 0;

                foreach (var transaction in lastMonthTransactions)
                {
                    if (incomeAccounts.Contains(transaction.CrAccNo))
                        lastMonthIncome += transaction.Amount;
                    else if (expenseAccounts.Contains(transaction.DrAccNo))
                        lastMonthExpenses += transaction.Amount;
                }

                decimal lastMonthProfitLoss = lastMonthIncome - lastMonthExpenses;

                return (profitLoss, lastMonthProfitLoss);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error calculating profit/loss for {companyCode}");
                return (0, 0);
            }
        }

        /// <summary>
        /// Calculate Total Assets from GeneralLedger table
        /// </summary>
        private async Task<decimal> CalculateTotalAssetsForCompanyAsync(string companyCode, DateTime asAtDate)
        {
            try
            {
                // Assets are accounts with positive balances
                // Get all asset accounts
                var assetAccounts = await _context.GlSetup
                    .Where(g => g.Glacctype == "ASSET" || g.GlAccMainGroup == "ASSET")
                    .Select(g => g.AccNo)
                    .ToListAsync();

                if (!assetAccounts.Any())
                    return 0;

                // Get the latest balances for asset accounts
                var assetBalances = await _context.GeneralLedgers
                    .Where(g => g.CompanyCode == companyCode
                                && g.Transdate <= asAtDate
                                && assetAccounts.Contains(g.Glname))
                    .GroupBy(g => g.Glname)
                    .Select(g => new
                    {
                        AccountName = g.Key,
                        LatestBalance = g.OrderByDescending(x => x.Transdate)
                                         .Select(x => x.AccBal)
                                         .FirstOrDefault() ?? 0
                    })
                    .ToListAsync();

                return assetBalances.Sum(a => a.LatestBalance);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error calculating total assets for {companyCode}");
                return 0;
            }
        }

        /// <summary>
        /// Helper: Determine if a member is active (3+ consecutive months of deposits)
        /// </summary>
        private bool IsMemberActive(List<DateTime> depositDates)
        {
            if (depositDates == null || depositDates.Count < 3)
                return false;

            var sortedDates = depositDates.OrderBy(d => d).ToList();

            var monthGroups = sortedDates
                .Select(d => new { Year = d.Year, Month = d.Month })
                .Distinct()
                .OrderBy(m => m.Year).ThenBy(m => m.Month)
                .ToList();

            int consecutiveCount = 1;
            for (int i = 1; i < monthGroups.Count; i++)
            {
                var current = monthGroups[i];
                var previous = monthGroups[i - 1];

                bool isConsecutive = false;
                if (current.Year == previous.Year && current.Month == previous.Month + 1)
                    isConsecutive = true;
                else if (current.Year == previous.Year + 1 && current.Month == 1 && previous.Month == 12)
                    isConsecutive = true;

                if (isConsecutive)
                {
                    consecutiveCount++;
                    if (consecutiveCount >= 3)
                        return true;
                }
                else
                {
                    consecutiveCount = 1;
                }
            }

            return false;
        }

        // ============================================================
        // OPTIMIZED COUNTY SACCO REPORT - Single Query Approach
        // ============================================================
        public async Task<CountySaccoReportViewModel> GetOptimizedCountySaccoReportAsync(
            string countyName, DateTime? endDate = null)
        {
            try
            {
                // Default to today if not provided
                if (!endDate.HasValue)
                    endDate = DateTime.Now.Date;

                // Create cache key
                var cacheKey = $"CountySaccoReport_{countyName}_{endDate.Value:yyyyMMdd}";

                // Try get from cache
                if (_cache.TryGetValue(cacheKey, out CountySaccoReportViewModel cachedReport))
                {
                    return cachedReport;
                }

                // Single query with all necessary data - NO START DATE FILTER
                var query = await _context.Companies
                    .Where(c => c.County != null && c.County.ToLower().Contains(countyName.ToLower()))
                    .Select(c => new
                    {
                        Company = c,
                        MemberCount = _context.Members.Count(m => m.CompanyCode == c.CompanyCode),
                        MaleCount = _context.Members.Count(m => m.CompanyCode == c.CompanyCode &&
                            (m.Sex == "M" || m.Sex == "MALE")),
                        FemaleCount = _context.Members.Count(m => m.CompanyCode == c.CompanyCode &&
                            (m.Sex == "F" || m.Sex == "FEMALE")),
                        ActiveCount = _context.ContribShares
                            .Where(cs => cs.CompanyCode == c.CompanyCode &&
                                cs.DepositsAmount > 0 &&
                                cs.ContrDate >= DateTime.Now.AddMonths(-3))
                            .Select(cs => cs.MemberNo)
                            .Distinct()
                            .Count(),
                        InclusionGrant = _context.Gltransactions
                            .Where(g => g.CompanyCode == c.CompanyCode &&
                                g.TransDate <= endDate &&  // ✅ Only filter by end date
                                g.TransDescript != null &&
                                g.TransDescript.ToLower().Contains("inclusion grant"))
                            .Sum(g => g.Amount),
                        MatchingGrant = _context.Gltransactions
                            .Where(g => g.CompanyCode == c.CompanyCode &&
                                g.TransDate <= endDate &&  // ✅ Only filter by end date
                                g.TransDescript != null &&
                                g.TransDescript.ToLower().Contains("matching grant"))
                            .Sum(g => g.Amount),
                        TotalIncome = _context.Gltransactions
                            .Where(g => g.CompanyCode == c.CompanyCode &&
                                g.TransDate <= endDate &&  // ✅ Only filter by end date
                                (_context.GlSetup.Any(gs => gs.AccNo == g.CrAccNo &&
                                    (gs.Glacctype == "INCOME" || gs.Glacctype == "REVENUE" || gs.GlAccMainGroup == "INCOME"))))
                            .Sum(g => g.Amount),
                        TotalExpenses = _context.Gltransactions
                            .Where(g => g.CompanyCode == c.CompanyCode &&
                                g.TransDate <= endDate &&  // ✅ Only filter by end date
                                (_context.GlSetup.Any(gs => gs.AccNo == g.DrAccNo &&
                                    (gs.Glacctype == "EXPENSE" || gs.Glacctype == "COST" || gs.GlAccMainGroup == "EXPENSE"))))
                            .Sum(g => g.Amount),
                        TotalAssets = _context.GeneralLedgers
                            .Where(g => g.CompanyCode == c.CompanyCode &&
                                g.Transdate <= endDate &&  // ✅ Only filter by end date
                                _context.GlSetup.Any(gs => gs.AccNo == g.Glname &&
                                    (gs.Glacctype == "ASSET" || gs.GlAccMainGroup == "ASSET")))
                            .GroupBy(g => g.Glname)
                            .Select(g => g.OrderByDescending(x => x.Transdate).FirstOrDefault().AccBal)
                            .Sum()
                    })
                    .ToListAsync();

                // Build summaries
                var saccoSummaries = query.Select(q => new SaccoReportSummary
                {
                    CompanyCode = q.Company.CompanyCode,
                    CompanyName = q.Company.CompanyName ?? q.Company.CompanyCode,
                    SubCounty = q.Company.SubCounty ?? "N/A",
                    Ward = q.Company.Ward ?? "N/A",
                    CSRegNO = q.Company.CSRegNO ?? "N/A",
                    TotalMembers = q.MemberCount,
                    MaleCount = q.MaleCount,
                    FemaleCount = q.FemaleCount,
                    OthersCount = q.MemberCount - q.MaleCount - q.FemaleCount,
                    ActiveCount = q.ActiveCount,
                    InactiveCount = q.MemberCount - q.ActiveCount,
                    InclusionGrant = q.InclusionGrant,
                    MatchingGrant = q.MatchingGrant,
                    ProfitLoss = q.TotalIncome - q.TotalExpenses,
                    TotalAssets = q.TotalAssets ?? 0
                }).ToList();

                // Calculate totals
                var totalMembers = saccoSummaries.Sum(s => s.TotalMembers);
                var totalAssets = saccoSummaries.Sum(s => s.TotalAssets);

                // Calculate percentages
                foreach (var summary in saccoSummaries)
                {
                    summary.PercentageOfTotalMembers = totalMembers > 0
                        ? (decimal)summary.TotalMembers / totalMembers * 100
                        : 0;
                    summary.PercentageOfTotalAssets = totalAssets > 0
                        ? summary.TotalAssets / totalAssets * 100
                        : 0;
                }

                var result = new CountySaccoReportViewModel
                {
                    CountyName = countyName,
                    ReportDate = DateTime.Now,
                    EndDate = endDate,  // ✅ Only end date
                    TotalCompanies = saccoSummaries.Count,
                    TotalMembers = totalMembers,
                    TotalMale = saccoSummaries.Sum(s => s.MaleCount),
                    TotalFemale = saccoSummaries.Sum(s => s.FemaleCount),
                    TotalOthers = saccoSummaries.Sum(s => s.OthersCount),
                    TotalActive = saccoSummaries.Sum(s => s.ActiveCount),
                    TotalInactive = saccoSummaries.Sum(s => s.InactiveCount),
                    TotalInclusionGrants = saccoSummaries.Sum(s => s.InclusionGrant),
                    TotalMatchingGrants = saccoSummaries.Sum(s => s.MatchingGrant),
                    TotalProfitLoss = saccoSummaries.Sum(s => s.ProfitLoss),
                    TotalAssets = totalAssets,
                    SaccoSummaries = saccoSummaries.OrderByDescending(s => s.TotalMembers).ToList(),
                    IsCountyView = true,
                    SelectedCompanyName = $"County: {countyName}",
                    SelectedCompanyCode = "ALL",
                    Companies = saccoSummaries.Select(s => new CompanyInfo
                    {
                        Code = s.CompanyCode,
                        Name = s.CompanyName
                    }).ToList()
                };

                // Cache for 15 minutes
                _cache.Set(cacheKey, result, TimeSpan.FromMinutes(15));

                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error generating optimized county SACCO report for {countyName}");
                throw;
            }
        }

        // ============================================================
        // OPTIMIZED CONTRIBUTION REPORT
        // ============================================================

        public async Task<CountyReportViewModel> GetOptimizedCountyReportAsync(
            string countyName, DateTime? startDate = null, DateTime? endDate = null)
        {
            try
            {
                if (!startDate.HasValue)
                    startDate = DateTime.Now.AddMonths(-12);
                if (!endDate.HasValue)
                    endDate = DateTime.Now;

                var cacheKey = $"CountyReport_{countyName}_{startDate.Value:yyyyMMdd}_{endDate.Value:yyyyMMdd}";

                if (_cache.TryGetValue(cacheKey, out CountyReportViewModel cachedReport))
                {
                    return cachedReport;
                }

                // Single optimized query
                var companiesData = await _context.Companies
                    .Where(c => c.County != null && c.County.ToLower().Contains(countyName.ToLower()))
                    .Select(c => new
                    {
                        c.CompanyCode,
                        c.CompanyName,
                        Members = _context.Members
                            .Where(m => m.CompanyCode == c.CompanyCode)
                            .Select(m => new { m.MemberNo, m.Sex })
                            .ToList(),
                        Contributions = _context.ContribShares
                            .Where(cs => cs.CompanyCode == c.CompanyCode)
                            .GroupBy(cs => cs.MemberNo)
                            .Select(g => new
                            {
                                MemberNo = g.Key,
                                ShareCapital = g.Sum(cs => cs.ShareCapitalAmount ?? 0),
                                Deposits = g.Sum(cs => cs.DepositsAmount ?? 0),
                                RegFee = g.Sum(cs => cs.RegFeeAmount ?? 0)
                            })
                            .ToList()
                    })
                    .ToListAsync();

                var summaries = new List<CompanyContributionSummary>();
                decimal totalContributions = 0;

                foreach (var company in companiesData)
                {
                    var memberLookup = company.Members.ToDictionary(m => m.MemberNo, m => m.Sex);
                    var contribLookup = company.Contributions.ToDictionary(c => c.MemberNo);

                    decimal femaleTotal = 0, maleTotal = 0, otherTotal = 0;
                    int femaleCount = 0, maleCount = 0, otherCount = 0;

                    foreach (var member in company.Members)
                    {
                        decimal shareCapital = 0, deposits = 0, regFee = 0;
                        if (contribLookup.TryGetValue(member.MemberNo, out var contrib))
                        {
                            shareCapital = contrib.ShareCapital;
                            deposits = contrib.Deposits;
                            regFee = contrib.RegFee;
                        }

                        var total = shareCapital + deposits + regFee;
                        var gender = NormalizeGender(member.Sex);

                        if (gender == "FEMALE")
                        {
                            femaleTotal += total;
                            femaleCount++;
                        }
                        else if (gender == "MALE")
                        {
                            maleTotal += total;
                            maleCount++;
                        }
                        else
                        {
                            otherTotal += total;
                            otherCount++;
                        }

                        totalContributions += total;
                    }

                    summaries.Add(new CompanyContributionSummary
                    {
                        CompanyCode = company.CompanyCode,
                        CompanyName = company.CompanyName ?? company.CompanyCode,
                        MemberCount = company.Members.Count,
                        TotalShareCapital = company.Contributions.Sum(c => c.ShareCapital),
                        TotalDeposits = company.Contributions.Sum(c => c.Deposits),
                        TotalRegistrationFees = company.Contributions.Sum(c => c.RegFee),
                        TotalContributions = femaleTotal + maleTotal + otherTotal,
                        FemaleContributions = femaleTotal,
                        MaleContributions = maleTotal,
                        OtherContributions = otherTotal,
                        FemaleCount = femaleCount,
                        MaleCount = maleCount,
                        OtherCount = otherCount,
                        AverageContributionPerMember = company.Members.Any() ?
                            (femaleTotal + maleTotal + otherTotal) / company.Members.Count : 0
                    });
                }

                // Calculate percentages
                foreach (var summary in summaries)
                {
                    summary.PercentageOfTotal = totalContributions > 0
                        ? (summary.TotalContributions / totalContributions) * 100
                        : 0;
                }

                var result = new CountyReportViewModel
                {
                    CountyName = countyName,
                    ReportDate = DateTime.Now,
                    StartDate = startDate,
                    EndDate = endDate,
                    TotalCompanies = summaries.Count,
                    TotalMembers = summaries.Sum(s => s.MemberCount),
                    TotalContributions = totalContributions,
                    TotalShareCapital = summaries.Sum(s => s.TotalShareCapital),
                    TotalDeposits = summaries.Sum(s => s.TotalDeposits),
                    TotalRegistrationFees = summaries.Sum(s => s.TotalRegistrationFees),
                    CompanySummaries = summaries.OrderByDescending(s => s.TotalContributions).ToList(),
                    GenderSummary = new GenderContributionSummary
                    {
                        FemaleTotal = summaries.Sum(s => s.FemaleContributions),
                        MaleTotal = summaries.Sum(s => s.MaleContributions),
                        OtherTotal = summaries.Sum(s => s.OtherContributions),
                        FemaleCount = summaries.Sum(s => s.FemaleCount),
                        MaleCount = summaries.Sum(s => s.MaleCount),
                        OtherCount = summaries.Sum(s => s.OtherCount)
                    },
                    IsCountyView = true
                };

                _cache.Set(cacheKey, result, TimeSpan.FromMinutes(15));
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error generating optimized county report for {countyName}");
                throw;
            }
        }

        // ============================================================
        // OPTIMIZED LOANS REPORT
        // ============================================================

        public async Task<CountyLoansReportViewModel> GetOptimizedCountyLoansReportAsync(
            string countyName, DateTime? asAtDate = null)
        {
            try
            {
                if (!asAtDate.HasValue)
                    asAtDate = DateTime.Now.Date;

                var cacheKey = $"CountyLoansReport_{countyName}_{asAtDate.Value:yyyyMMdd}";

                if (_cache.TryGetValue(cacheKey, out CountyLoansReportViewModel cachedReport))
                {
                    return cachedReport;
                }

                // Single optimized query
                var countyData = await _context.Companies
                    .Where(c => c.County != null && c.County.ToLower().Contains(countyName.ToLower()))
                    .Select(c => new
                    {
                        c.CompanyCode,
                        c.CompanyName,
                        Loans = _context.Loans
                            .Where(l => l.CompanyCode == c.CompanyCode)
                            .Select(l => new
                            {
                                l.LoanNo,
                                l.MemberNo,
                                l.LoanAmt,
                                l.Aamount,
                                l.LoanCode,
                                l.Interest,
                                Balance = _context.Loanbal
                                    .Where(lb => lb.LoanNo == l.LoanNo && lb.Companycode == c.CompanyCode)
                                    .Select(lb => lb.Balance)
                                    .FirstOrDefault(),
                                LastPaymentDate = _context.Repay
                                    .Where(r => r.LoanNo == l.LoanNo && r.CompanyCode == c.CompanyCode)
                                    .OrderByDescending(r => r.DateReceived)
                                    .Select(r => r.DateReceived)
                                    .FirstOrDefault(),
                                DisbursementDate = _context.Cheques
                                    .Where(ch => ch.LoanNo == l.LoanNo && ch.CompanyCode == c.CompanyCode)
                                    .Select(ch => ch.DateIssued)
                                    .FirstOrDefault()
                            })
                            .ToList()
                    })
                    .ToListAsync();

                var saccoSummaries = new List<SaccoLoanSummary>();

                foreach (var company in countyData)
                {
                    var loanBalances = company.Loans.Where(l => l.Balance > 0).Sum(l => l.Balance);
                    var totalArrears30 = 0m;
                    var totalArrears60 = 0m;
                    var totalArrears90 = 0m;
                    var loansInArrears30 = 0;
                    var loansInArrears60 = 0;
                    var loansInArrears90 = 0;

                    foreach (var loan in company.Loans)
                    {
                        if (loan.Balance <= 0) continue;

                        var daysInArrears = CalculateDaysInArrears(
                            asAtDate.Value,
                            loan.LastPaymentDate ?? DateTime.MinValue,
                            loan.DisbursementDate ?? DateTime.Now,
                            30 // Default grace period
                        );

                        if (daysInArrears > 30)
                        {
                            totalArrears30 += loan.Balance;
                            loansInArrears30++;
                        }
                        if (daysInArrears > 60)
                        {
                            totalArrears60 += loan.Balance;
                            loansInArrears60++;
                        }
                        if (daysInArrears > 90)
                        {
                            totalArrears90 += loan.Balance;
                            loansInArrears90++;
                        }
                    }

                    saccoSummaries.Add(new SaccoLoanSummary
                    {
                        CompanyCode = company.CompanyCode,
                        CompanyName = company.CompanyName ?? company.CompanyCode,
                        NumberOfLoans = company.Loans.Count,
                        NumberOfLoanees = company.Loans.Select(l => l.MemberNo).Distinct().Count(),
                        TotalLoanAmount = company.Loans.Sum(l => l.LoanAmt ?? l.Aamount ?? 0),
                        TotalLoanBalance = loanBalances,
                        TotalArrears30 = totalArrears30,
                        TotalArrears60 = totalArrears60,
                        TotalArrears90 = totalArrears90,
                        LoansInArrears30 = loansInArrears30,
                        LoansInArrears60 = loansInArrears60,
                        LoansInArrears90 = loansInArrears90,
                        TotalLoansPaid = company.Loans.Where(l => l.Balance == 0).Sum(l => l.LoanAmt ?? l.Aamount ?? 0),
                        PAR30 = loanBalances > 0 ? (totalArrears30 / loanBalances) * 100 : 0,
                        PAR60 = loanBalances > 0 ? (totalArrears60 / loanBalances) * 100 : 0,
                        PAR90 = loanBalances > 0 ? (totalArrears90 / loanBalances) * 100 : 0,
                        PortfolioHealth = GetPortfolioHealth(loanBalances > 0 ? (totalArrears30 / loanBalances) * 100 : 0)
                    });
                }

                var totalBalance = saccoSummaries.Sum(s => s.TotalLoanBalance);
                var totalArrears = saccoSummaries.Sum(s => s.TotalArrears30);

                var result = new CountyLoansReportViewModel
                {
                    CountyName = countyName,
                    ReportDate = DateTime.Now,
                    AsAtDate = asAtDate,
                    TotalCompanies = saccoSummaries.Count,
                    TotalLoans = saccoSummaries.Sum(s => s.NumberOfLoans),
                    TotalLoanees = saccoSummaries.Sum(s => s.NumberOfLoanees),
                    TotalLoanAmount = saccoSummaries.Sum(s => s.TotalLoanAmount),
                    TotalLoanBalance = totalBalance,
                    TotalLoansPaid = saccoSummaries.Sum(s => s.TotalLoansPaid),
                    TotalInterestFromLoans = saccoSummaries.Sum(s => s.TotalInterestFromLoans),
                    TotalPenaltyAmount = saccoSummaries.Sum(s => s.TotalPenaltyAmount),
                    OverallPAR30 = totalBalance > 0 ? (totalArrears / totalBalance) * 100 : 0,
                    SaccoSummaries = saccoSummaries.OrderByDescending(s => s.TotalLoanBalance).ToList(),
                    IsCountyView = true
                };

                _cache.Set(cacheKey, result, TimeSpan.FromMinutes(15));
                return result;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error generating optimized county loans report for {countyName}");
                throw;
            }
        }

        private int CalculateDaysInArrears(DateTime asAtDate, DateTime lastPaymentDate, DateTime disbursementDate, int gracePeriod)
        {
            if (lastPaymentDate != DateTime.MinValue)
            {
                var nextDueDate = lastPaymentDate.AddMonths(1);
                if (asAtDate > nextDueDate)
                    return Math.Max(0, (asAtDate - nextDueDate).Days - gracePeriod);
                return 0;
            }
            else
            {
                var firstDueDate = disbursementDate.AddMonths(1);
                if (asAtDate > firstDueDate)
                    return Math.Max(0, (asAtDate - firstDueDate).Days - gracePeriod);
                return 0;
            }
        }
    }
}
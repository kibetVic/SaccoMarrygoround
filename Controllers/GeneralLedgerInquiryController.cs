// Controllers/GeneralLedgerInquiryController.cs
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using SACCOBlockChainSystem.Data;
using SACCOBlockChainSystem.Models;
using SACCOBlockChainSystem.Models.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace SACCOBlockChainSystem.Controllers
{
    [Authorize]
    public class GeneralLedgerInquiryController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly ILogger<GeneralLedgerInquiryController> _logger;

        public GeneralLedgerInquiryController(
            ApplicationDbContext context,
            ILogger<GeneralLedgerInquiryController> logger)
        {
            _context = context;
            _logger = logger;
        }

        // ===============================
        // GET: /GLInquiry
        // ===============================
        [HttpGet]
        public async Task<IActionResult> Index()
        {
            try
            {
                var companyCode = GetCompanyCode();

                var model = new GeneralLedgerInquiryViewModel
                {
                    StartDate = DateTime.Now.AddMonths(-1),
                    EndDate = DateTime.Now,
                    Accounts = await GetActiveAccounts(companyCode)
                };

                ViewBag.CompanyCode = companyCode;
                ViewBag.CompanyName = GetCompanyName();

                return View(model);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading GL Inquiry page");
                TempData["Error"] = $"Error loading page: {ex.Message}";
                return View(new GeneralLedgerInquiryViewModel());
            }
        }

        // ===============================
        // POST: /GLInquiry/Search
        // ===============================
        [HttpPost("Search")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Search([FromForm] GeneralLedgerInquiryViewModel model)
        {
            try
            {
                var companyCode = GetCompanyCode();

                // Validate dates
                if (model.StartDate > model.EndDate)
                {
                    TempData["Error"] = "Start date cannot be after end date.";
                    model.Accounts = await GetActiveAccounts(companyCode);
                    return View("Index", model);
                }

                if (string.IsNullOrEmpty(model.SelectedAccountNo))
                {
                    TempData["Error"] = "Please select an account.";
                    model.Accounts = await GetActiveAccounts(companyCode);
                    return View("Index", model);
                }

                // Get account details
                var account = await _context.GlSetup
                    .FirstOrDefaultAsync(x => x.AccNo == model.SelectedAccountNo
                                           && x.CompanyCode == companyCode);

                if (account == null)
                {
                    TempData["Error"] = "Selected account not found.";
                    model.Accounts = await GetActiveAccounts(companyCode);
                    return View("Index", model);
                }

                model.SelectedAccountName = account.Glaccname;
                model.CurrentAccount = $"{account.AccNo} - {account.Glaccname}";

                // Opening balance as of day BEFORE start date
                DateTime openingBalanceDate = model.StartDate.AddDays(-1);
                model.OpeningBalance = await CalculateAccountBalance(
                    model.SelectedAccountNo,
                    openingBalanceDate,
                    companyCode);

                _logger.LogInformation($"Opening balance as of {openingBalanceDate:yyyy-MM-dd}: {model.OpeningBalance}");

                // GET TRANSACTIONS FROM ALL SOURCES (with de-duplication)
                var transactions = new List<GeneralLedgerTransaction>();
                DateTime endDateInclusive = model.EndDate.Date.AddDays(1);

                // Track voucher numbers already added — normalized for safe comparison
                var seenVouchers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                string NormalizeKey(string? voucher)
                    => string.IsNullOrWhiteSpace(voucher)
                        ? string.Empty
                        : voucher.Trim().ToUpperInvariant();

                // Build a fallback key when the voucher number is missing
                string BuildKey(string? voucher, string? transNo, DateTime? date)
                {
                    var v = NormalizeKey(voucher);
                    if (!string.IsNullOrEmpty(v)) return v;

                    var t = NormalizeKey(transNo);
                    return $"{t}|{date:yyyyMMdd}";
                }

                // ---------------------------------------------------------------
                // 1. Gltransactions — PRIMARY SOURCE (posted GL is the truth)
                // ---------------------------------------------------------------
                var glTransactions = await _context.Gltransactions
                    .Where(x => (x.DrAccNo == model.SelectedAccountNo || x.CrAccNo == model.SelectedAccountNo)
                             && x.TransDate >= model.StartDate.Date
                             && x.TransDate < endDateInclusive
                             && x.CompanyCode == companyCode
                             && x.DocPosted == 1)
                    .OrderBy(x => x.TransDate)
                    .ThenBy(x => x.Id)
                    .ToListAsync();

                _logger.LogInformation($"Found {glTransactions.Count} transactions in Gltransaction table");

                foreach (var gl in glTransactions)
                {
                    bool isDebit = gl.DrAccNo == model.SelectedAccountNo;
                    bool isCredit = gl.CrAccNo == model.SelectedAccountNo;
                    string memberNo = ExtractMemberNoFromDescription(gl.TransDescript);

                    var key = BuildKey(gl.DocumentNo, gl.TransactionNo, gl.TransDate);
                    seenVouchers.Add(key);

                    transactions.Add(new GeneralLedgerTransaction
                    {
                        AuditId = gl.AuditId,
                        TransactionDate = gl.TransDate,
                        TransactionNo = gl.TransactionNo ?? gl.DocumentNo,
                        TransactionRemarks = gl.TransDescript ?? "No description",
                        MemberNo = memberNo,
                        DebitAmount = isDebit ? gl.Amount : 0,
                        CreditAmount = isCredit ? gl.Amount : 0,
                        DocumentNo = gl.DocumentNo,
                        Source = gl.Module ?? "GL",
                        Posted = gl.DocPosted == 1,
                        PostedDate = gl.AuditDateTime ?? gl.AuditTime,
                        Reference = gl.ChequeNo ?? gl.DocumentNo
                    });
                }

                // ---------------------------------------------------------------
                // 2. Contribs — separate flow, but still guard against dupes
                // ---------------------------------------------------------------
                var contributions = await _context.Contribs
                    .Where(x => x.CompanyCode == companyCode
                             && x.ContrDate >= model.StartDate.Date
                             && x.ContrDate < endDateInclusive
                             && x.Amount > 0)
                    .Include(x => x.SharescodeNavigation)
                    .ToListAsync();

                _logger.LogInformation($"Found {contributions.Count} contributions in Contrib table");

                foreach (var contrib in contributions)
                {
                    bool affectsAccount = false;
                    decimal amount = contrib.Amount ?? 0;

                    if (contrib.SharescodeNavigation != null)
                    {
                        if (contrib.SharescodeNavigation.SharesAcc == model.SelectedAccountNo ||
                            contrib.SharescodeNavigation.ContraAcc == model.SelectedAccountNo)
                        {
                            affectsAccount = true;
                        }
                    }

                    if (!affectsAccount) continue;

                    // Skip if this contribution was already posted to GL under the same receipt/voucher
                    var contribKey = BuildKey(
                        contrib.ReceiptNo ?? contrib.TransactionNo,
                        contrib.TransactionNo,
                        contrib.ContrDate ?? contrib.TransDate);

                    if (!string.IsNullOrEmpty(contribKey) && seenVouchers.Contains(contribKey))
                    {
                        _logger.LogInformation($"Skipping contribution {contribKey} — already in GL.");
                        continue;
                    }

                    seenVouchers.Add(contribKey);

                    bool isDebit = contrib.SharescodeNavigation?.ContraAcc == model.SelectedAccountNo;
                    bool isCredit = contrib.SharescodeNavigation?.SharesAcc == model.SelectedAccountNo;

                    transactions.Add(new GeneralLedgerTransaction
                    {
                        AuditId = contrib.AuditId,
                        TransactionDate = contrib.ContrDate ?? contrib.TransDate ?? DateTime.Now,
                        TransactionNo = contrib.TransactionNo ?? contrib.ReceiptNo,
                        TransactionRemarks = $"Contribution - {contrib.SharescodeNavigation?.SharesType ?? contrib.Sharescode} - {contrib.Remarks}",
                        MemberNo = contrib.MemberNo,
                        DebitAmount = isDebit ? amount : 0,
                        CreditAmount = isCredit ? amount : 0,
                        DocumentNo = contrib.ReceiptNo,
                        Source = "CONTRIBUTION",
                        Posted = contrib.Posted == "Y",
                        PostedDate = contrib.AuditDateTime ?? contrib.AuditTime,
                        Reference = contrib.ChequeNo
                    });
                }

                // ---------------------------------------------------------------
                // 3. Journals — ONLY if the voucher was not already in Gltransactions
                // ---------------------------------------------------------------
                var journalEntries = await _context.Journals
                    .Where(x => x.ACCNO == model.SelectedAccountNo
                             && x.TRANSDATE >= model.StartDate.Date
                             && x.TRANSDATE < endDateInclusive
                             && x.CompanyCode == companyCode
                             && x.POSTED == true)
                    .OrderBy(x => x.TRANSDATE)
                    .ThenBy(x => x.JVID)
                    .ToListAsync();

                _logger.LogInformation($"Found {journalEntries.Count} entries in Journals table");

                foreach (var j in journalEntries)
                {
                    var key = BuildKey(j.VNO, j.Transactionno, j.TRANSDATE);

                    // Skip if this voucher already exists in Gltransactions (or Contribs)
                    if (!string.IsNullOrEmpty(key) && seenVouchers.Contains(key))
                    {
                        _logger.LogInformation($"Skipping Journals entry {key} — already in GL.");
                        continue;
                    }

                    seenVouchers.Add(key);

                    transactions.Add(new GeneralLedgerTransaction
                    {
                        AuditId = j.AUDITID,
                        TransactionDate = j.TRANSDATE ?? DateTime.Now,
                        TransactionNo = j.Transactionno ?? j.VNO,
                        TransactionRemarks = j.NARATION ?? "No description",
                        MemberNo = j.MEMBERNO ?? "-",
                        DebitAmount = j.TRANSTYPE == "DR" ? j.AMOUNT ?? 0 : 0,
                        CreditAmount = j.TRANSTYPE == "CR" ? j.AMOUNT ?? 0 : 0,
                        DocumentNo = j.VNO,
                        Source = "JOURNAL",
                        Posted = j.POSTED,
                        PostedDate = j.POSTEDDATE,
                        Reference = $"JV {j.VNO}"
                    });
                }

                // ---------------------------------------------------------------
                // 4. JournalsListings — ONLY if not already in GL or Journals
                // ---------------------------------------------------------------
                var journalListings = await _context.JournalsListings
                    .Where(x => x.AccountNo == model.SelectedAccountNo
                             && x.TransDate >= model.StartDate.Date
                             && x.TransDate < endDateInclusive
                             && x.CompanyCode == companyCode
                             && x.TransType != "REF"
                             && x.TransType != "GRP")
                    .OrderBy(x => x.TransDate)
                    .ThenBy(x => x.JlId)
                    .ToListAsync();

                _logger.LogInformation($"Found {journalListings.Count} entries in JournalsListings table");

                foreach (var j in journalListings)
                {
                    var key = BuildKey(j.VoucherNo, j.VoucherNo, j.TransDate);

                    // Skip if this voucher already exists in GL, Contribs, or Journals
                    if (!string.IsNullOrEmpty(key) && seenVouchers.Contains(key))
                    {
                        _logger.LogInformation($"Skipping JournalsListings entry {key} — already added.");
                        continue;
                    }

                    seenVouchers.Add(key);

                    transactions.Add(new GeneralLedgerTransaction
                    {
                        AuditId = j.AuditId,
                        TransactionDate = j.TransDate ?? DateTime.Now,
                        TransactionNo = j.VoucherNo,
                        TransactionRemarks = j.Narration ?? "No description",
                        MemberNo = j.MemberNo ?? "-",
                        DebitAmount = j.AmountDr ?? 0,
                        CreditAmount = j.AmountCr ?? 0,
                        DocumentNo = j.VoucherNo,
                        Source = "DRAFT",
                        Posted = j.Posted,
                        PostedDate = j.PostedDate,
                        Reference = j.VoucherNo
                    });
                }

                // Sort all transactions by date
                transactions = transactions
                    .OrderBy(x => x.TransactionDate)
                    .ThenBy(x => x.TransactionNo)
                    .ToList();

                model.Transactions = transactions;

                // Calculate running balance
                decimal runningBalance = model.OpeningBalance;
                foreach (var transaction in model.Transactions)
                {
                    if (account.Normalbal == "DR")
                        runningBalance += transaction.DebitAmount - transaction.CreditAmount;
                    else
                        runningBalance += transaction.CreditAmount - transaction.DebitAmount;

                    transaction.RunningBalance = runningBalance;
                }

                // Calculate period totals
                var periodDebit = model.Transactions.Sum(x => x.DebitAmount);
                var periodCredit = model.Transactions.Sum(x => x.CreditAmount);

                if (account.Normalbal == "DR")
                    model.BookBalance = model.OpeningBalance + periodDebit - periodCredit;
                else
                    model.BookBalance = model.OpeningBalance + periodCredit - periodDebit;

                model.Accounts = await GetActiveAccounts(companyCode);

                _logger.LogInformation($"GL Inquiry executed for Account: {model.SelectedAccountNo}, " +
                    $"Period: {model.StartDate:dd/MM/yyyy} - {model.EndDate:dd/MM/yyyy}, " +
                    $"Found {model.Transactions.Count} transactions");

                return View("Index", model);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error executing GL Inquiry");
                TempData["Error"] = $"Error executing inquiry: {ex.Message}";
                return RedirectToAction(nameof(Index));
            }
        }


        // ===============================
        // Private Helper Methods
        // ===============================
        private string GetCompanyCode()
        {
            var claim = User.FindFirst("CompanyCode");
            return claim?.Value ?? "001";
        }

        private string GetCompanyName()
        {
            var claim = User.FindFirst("CompanyName");
            return claim?.Value ?? "Main SACCO";
        }

        private string ExtractMemberNoFromDescription(string? description)
        {
            if (string.IsNullOrEmpty(description))
                return "-";

            var words = description.Split(' ', '-', ',');
            foreach (var word in words)
            {
                if ((word.StartsWith("M") || word.StartsWith("MEM") || word.StartsWith("MBR")) && word.Length >= 4)
                {
                    return word;
                }
                if (word.Length >= 6 && word.Length <= 10 && word.All(char.IsDigit))
                {
                    return word;
                }
            }
            return "-";
        }

        private async Task<List<AccountDropdownViewModel>> GetActiveAccounts(string companyCode)
        {
            return await _context.GlSetup
                .Where(x => x.Status == true
                         && x.CompanyCode == companyCode)
                .OrderBy(x => x.AccNo)
                .Select(x => new AccountDropdownViewModel
                {
                    AccountNo = x.AccNo ?? "",
                    AccountName = x.Glaccname ?? "",
                    NormalBalance = x.Normalbal,
                    IsActive = x.Status
                })
                .ToListAsync();
        }

        // =====================================================================
        // CALCULATE ACCOUNT BALANCE (de-duplicated across GL / Journals / Listings)
        // =====================================================================
        private async Task<decimal> CalculateAccountBalance(
            string accountNo,
            DateTime asAtDate,
            string companyCode)
        {
            var account = await _context.GlSetup
                .FirstOrDefaultAsync(x => x.AccNo == accountNo
                                       && x.CompanyCode == companyCode);

            var openingBalance = account?.OpeningBal ?? 0;

            decimal totalDebit = 0;
            decimal totalCredit = 0;

            // Normalized voucher set — tracks which vouchers are already counted from GL
            var seenVouchers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string NormalizeKey(string? voucher)
                => string.IsNullOrWhiteSpace(voucher)
                    ? string.Empty
                    : voucher.Trim().ToUpperInvariant();

            // ---------------------------------------------------------------
            // 1. Gltransactions — PRIMARY SOURCE (posted GL is the truth)
            // ---------------------------------------------------------------
            var glTransactions = await _context.Gltransactions
                .Where(x => (x.DrAccNo == accountNo || x.CrAccNo == accountNo)
                         && x.TransDate <= asAtDate
                         && x.CompanyCode == companyCode
                         && x.DocPosted == 1)
                .ToListAsync();

            if (glTransactions.Any())
            {
                totalDebit += glTransactions.Where(x => x.DrAccNo == accountNo).Sum(x => x.Amount);
                totalCredit += glTransactions.Where(x => x.CrAccNo == accountNo).Sum(x => x.Amount);

                // Register every voucher we just counted so lower-priority tables skip them
                foreach (var gl in glTransactions)
                {
                    var key = NormalizeKey(gl.DocumentNo);
                    if (!string.IsNullOrEmpty(key))
                        seenVouchers.Add(key);
                }
            }

            // ---------------------------------------------------------------
            // 2. Journals — ONLY rows whose VNO is NOT already in GL
            // ---------------------------------------------------------------
            var journalEntries = await _context.Journals
                .Where(x => x.ACCNO == accountNo
                         && x.TRANSDATE <= asAtDate
                         && x.CompanyCode == companyCode
                         && x.POSTED == true)
                .ToListAsync();

            // Filter in memory so we can use the normalized comparison
            var journalsToCount = journalEntries
                .Where(x =>
                {
                    var key = NormalizeKey(x.VNO);
                    return string.IsNullOrEmpty(key) || !seenVouchers.Contains(key);
                })
                .ToList();

            if (journalsToCount.Any())
            {
                totalDebit += journalsToCount
                    .Where(x => x.TRANSTYPE == "DR")
                    .Sum(x => x.AMOUNT ?? 0);

                totalCredit += journalsToCount
                    .Where(x => x.TRANSTYPE == "CR")
                    .Sum(x => x.AMOUNT ?? 0);

                // Register these too so JournalsListings doesn't double-count them
                foreach (var j in journalsToCount)
                {
                    var key = NormalizeKey(j.VNO);
                    if (!string.IsNullOrEmpty(key))
                        seenVouchers.Add(key);
                }
            }

            // ---------------------------------------------------------------
            // 3. JournalsListings — ONLY rows whose VoucherNo is NOT already counted
            // ---------------------------------------------------------------
            var journalListings = await _context.JournalsListings
                .Where(x => x.AccountNo == accountNo
                         && x.TransDate <= asAtDate
                         && x.CompanyCode == companyCode
                         && x.TransType != "REF"
                         && x.TransType != "GRP")
                .ToListAsync();

            var listingsToCount = journalListings
                .Where(x =>
                {
                    var key = NormalizeKey(x.VoucherNo);
                    return string.IsNullOrEmpty(key) || !seenVouchers.Contains(key);
                })
                .ToList();

            if (listingsToCount.Any())
            {
                totalDebit += listingsToCount.Sum(x => x.AmountDr ?? 0);
                totalCredit += listingsToCount.Sum(x => x.AmountCr ?? 0);
            }

            // ---------------------------------------------------------------
            // Final balance
            // ---------------------------------------------------------------
            if (account?.Normalbal == "DR")
                return openingBalance + totalDebit - totalCredit;

            return openingBalance + totalCredit - totalDebit;
        }


        // =====================================================================
        // GET ALL ACCOUNT TRANSACTIONS (de-duplicated across GL / Journals / Listings)
        // =====================================================================
        private async Task<List<GeneralLedgerTransaction>> GetAllAccountTransactions(
            string accountNo,
            DateTime startDate,
            DateTime endDate,
            string companyCode,
            int? limit = null)
        {
            var result = new List<GeneralLedgerTransaction>();

            // Normalized voucher set — GL wins, then Journals, then JournalsListings
            var seenVouchers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            string NormalizeKey(string? voucher)
                => string.IsNullOrWhiteSpace(voucher)
                    ? string.Empty
                    : voucher.Trim().ToUpperInvariant();

            // Fallback key only used when the voucher number is missing
            string BuildFallbackKey(string? transNo, DateTime? date)
                => $"{NormalizeKey(transNo)}|{date:yyyyMMdd}";

            // ---------------------------------------------------------------
            // 1. Gltransactions — PRIMARY SOURCE
            // ---------------------------------------------------------------
            var glTransactions = await _context.Gltransactions
                .Where(x => (x.DrAccNo == accountNo || x.CrAccNo == accountNo)
                         && x.TransDate >= startDate
                         && x.TransDate <= endDate
                         && x.CompanyCode == companyCode
                         && x.DocPosted == 1)
                .OrderBy(x => x.TransDate)
                .ThenBy(x => x.Id)
                .ToListAsync();

            foreach (var gl in glTransactions)
            {
                bool isDebit = gl.DrAccNo == accountNo;
                bool isCredit = gl.CrAccNo == accountNo;
                string memberNo = ExtractMemberNoFromDescription(gl.TransDescript);

                var key = NormalizeKey(gl.DocumentNo);
                if (string.IsNullOrEmpty(key))
                    key = BuildFallbackKey(gl.TransactionNo, gl.TransDate);

                seenVouchers.Add(key);

                result.Add(new GeneralLedgerTransaction
                {
                    AuditId = gl.AuditId,
                    TransactionDate = gl.TransDate,
                    TransactionNo = gl.TransactionNo ?? gl.DocumentNo,
                    TransactionRemarks = gl.TransDescript ?? "No description",
                    MemberNo = memberNo,
                    DebitAmount = isDebit ? gl.Amount : 0,
                    CreditAmount = isCredit ? gl.Amount : 0,
                    DocumentNo = gl.DocumentNo,
                    Source = gl.Module ?? "GL",
                    Posted = gl.DocPosted == 1,
                    PostedDate = gl.AuditDateTime ?? gl.AuditTime,
                    Reference = gl.ChequeNo ?? gl.DocumentNo
                });
            }

            // ---------------------------------------------------------------
            // 2. Journals — ONLY if the voucher is not already in GL
            // ---------------------------------------------------------------
            var journalEntries = await _context.Journals
                .Where(x => x.ACCNO == accountNo
                         && x.TRANSDATE >= startDate
                         && x.TRANSDATE <= endDate
                         && x.CompanyCode == companyCode
                         && x.POSTED == true)
                .OrderBy(x => x.TRANSDATE)
                .ThenBy(x => x.JVID)
                .ToListAsync();

            foreach (var j in journalEntries)
            {
                var key = NormalizeKey(j.VNO);
                if (string.IsNullOrEmpty(key))
                    key = BuildFallbackKey(j.Transactionno, j.TRANSDATE);

                if (seenVouchers.Contains(key))
                    continue; // already added from GL

                seenVouchers.Add(key);

                result.Add(new GeneralLedgerTransaction
                {
                    AuditId = j.AUDITID,
                    TransactionDate = j.TRANSDATE ?? DateTime.Now,
                    TransactionNo = j.Transactionno ?? j.VNO,
                    TransactionRemarks = j.NARATION ?? "No description",
                    MemberNo = j.MEMBERNO ?? "-",
                    DebitAmount = j.TRANSTYPE == "DR" ? j.AMOUNT ?? 0 : 0,
                    CreditAmount = j.TRANSTYPE == "CR" ? j.AMOUNT ?? 0 : 0,
                    DocumentNo = j.VNO,
                    Source = "JOURNAL",
                    Posted = j.POSTED,
                    PostedDate = j.POSTEDDATE,
                    Reference = $"JV {j.VNO}"
                });
            }

            // ---------------------------------------------------------------
            // 3. JournalsListings — ONLY if not already in GL or Journals
            // ---------------------------------------------------------------
            var journalListings = await _context.JournalsListings
                .Where(x => x.AccountNo == accountNo
                         && x.TransDate >= startDate
                         && x.TransDate <= endDate
                         && x.CompanyCode == companyCode
                         && x.TransType != "REF"
                         && x.TransType != "GRP")
                .OrderBy(x => x.TransDate)
                .ThenBy(x => x.JlId)
                .ToListAsync();

            foreach (var j in journalListings)
            {
                var key = NormalizeKey(j.VoucherNo);
                if (string.IsNullOrEmpty(key))
                    key = BuildFallbackKey(j.VoucherNo, j.TransDate);

                if (seenVouchers.Contains(key))
                    continue; // already added from GL or Journals

                seenVouchers.Add(key);

                result.Add(new GeneralLedgerTransaction
                {
                    AuditId = j.AuditId,
                    TransactionDate = j.TransDate ?? DateTime.Now,
                    TransactionNo = j.VoucherNo,
                    TransactionRemarks = j.Narration ?? "No description",
                    MemberNo = j.MemberNo ?? "-",
                    DebitAmount = j.AmountDr ?? 0,
                    CreditAmount = j.AmountCr ?? 0,
                    DocumentNo = j.VoucherNo,
                    Source = "DRAFT",
                    Posted = j.Posted,
                    PostedDate = j.PostedDate,
                    Reference = j.VoucherNo
                });
            }

            // Sort and limit
            result = result
                .OrderBy(x => x.TransactionDate)
                .ThenBy(x => x.TransactionNo)
                .ToList();

            if (limit.HasValue)
                result = result.Take(limit.Value).ToList();

            return result;
        }

        private string GenerateCsvStatement(
            GlSetup account,
            List<GeneralLedgerTransaction> transactions,
            decimal openingBalance,
            DateTime startDate,
            DateTime endDate)
        {
            var sb = new System.Text.StringBuilder();

            // Header
            sb.AppendLine($"General Ledger Statement");
            sb.AppendLine($"Account: {account.AccNo} - {account.Glaccname}");
            sb.AppendLine($"Period: {startDate:dd/MM/yyyy} to {endDate:dd/MM/yyyy}");
            sb.AppendLine($"Opening Balance: {openingBalance.ToString("N2")}");
            sb.AppendLine();

            // Column Headers
            sb.AppendLine("Date,Transaction No,Description,Member No,Debit,Credit,Balance,Source");

            // Process each transaction - NO DIVISION BY 100
            foreach (var t in transactions)
            {
                sb.AppendLine(
                    $"{t.TransactionDate:dd/MM/yyyy}," +
                    $"{t.TransactionNo}," +
                    $"\"{t.TransactionRemarks?.Replace("\"", "\"\"")}\"," +
                    $"{t.MemberNo}," +
                    $"{t.DebitAmount.ToString("N2")}," +
                    $"{t.CreditAmount.ToString("N2")}," +
                    $"{t.RunningBalance.ToString("N2")}," +
                    $"{t.Source}");
            }

            // Footer
            sb.AppendLine();
            sb.AppendLine($"Total Debits: {transactions.Sum(x => x.DebitAmount).ToString("N2")}");
            sb.AppendLine($"Total Credits: {transactions.Sum(x => x.CreditAmount).ToString("N2")}");
            sb.AppendLine($"Closing Balance: {(transactions.Any() ? transactions.Last().RunningBalance : openingBalance).ToString("N2")}");
            sb.AppendLine($"Generated: {DateTime.Now:dd/MM/yyyy HH:mm:ss}");

            return sb.ToString();
        }






        // ===============================
        // GET: /GLInquiry/DownloadStatement
        // ===============================
        [HttpGet("DownloadStatement")]
        public async Task<IActionResult> DownloadStatement(string accountNo, DateTime startDate, DateTime endDate)
        {
            try
            {
                var companyCode = GetCompanyCode();

                var account = await _context.GlSetup
                    .FirstOrDefaultAsync(x => x.AccNo == accountNo
                                           && x.CompanyCode == companyCode);

                if (account == null)
                    return NotFound();

                var transactions = await GetAllAccountTransactions(
                    accountNo, startDate, endDate, companyCode);

                var openingBalance = await CalculateAccountBalance(
                    accountNo, startDate.AddDays(-1), companyCode);

                // Generate CSV content - NO DIVISION BY 100
                var csv = GenerateCsvStatement(account, transactions, openingBalance, startDate, endDate);

                var fileName = $"GL_Statement_{accountNo}_{startDate:yyyyMMdd}_{endDate:yyyyMMdd}.csv";
                var bytes = System.Text.Encoding.UTF8.GetBytes(csv);

                return File(bytes, "text/csv", fileName);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error downloading statement");
                TempData["Error"] = $"Error downloading statement: {ex.Message}";
                return RedirectToAction(nameof(Index));
            }
        }

        // ===============================
        // GET: /GLInquiry/ExportToPdf
        // ===============================
        [HttpGet("ExportToPdf")]
        public async Task<IActionResult> ExportToPdf(string accountNo, DateTime startDate, DateTime endDate)
        {
            try
            {
                var companyCode = GetCompanyCode();
                var companyName = GetCompanyName();
                var printedBy = User.Identity?.Name ?? "System";

                var account = await _context.GlSetup
                    .FirstOrDefaultAsync(x => x.AccNo == accountNo
                                           && x.CompanyCode == companyCode);

                if (account == null)
                    return NotFound();

                var transactions = await GetAllAccountTransactions(
                    accountNo, startDate, endDate, companyCode);

                var openingBalance = await CalculateAccountBalance(
                    accountNo, startDate.AddDays(-1), companyCode);

                // Calculate running balance for PDF
                decimal runningBalance = openingBalance;
                foreach (var t in transactions)
                {
                    if (account.Normalbal == "DR")
                    {
                        runningBalance += t.DebitAmount - t.CreditAmount;
                    }
                    else
                    {
                        runningBalance += t.CreditAmount - t.DebitAmount;
                    }
                    t.RunningBalance = runningBalance;
                }

                var periodDebit = transactions.Sum(x => x.DebitAmount);
                var periodCredit = transactions.Sum(x => x.CreditAmount);
                decimal closingBalance = runningBalance;

                using var stream = new MemoryStream();

                QuestPDF.Fluent.Document.Create(container =>
                {
                    container.Page(page =>
                    {
                        page.Size(PageSizes.A4.Portrait());
                        page.MarginTop(2f, Unit.Centimetre);
                        page.MarginBottom(2f, Unit.Centimetre);
                        page.MarginLeft(1.5f, Unit.Centimetre);
                        page.MarginRight(1.5f, Unit.Centimetre);
                        page.DefaultTextStyle(x => x.FontSize(9).FontFamily(Fonts.Arial));

                        page.Header().Column(header =>
                        {
                            header.Item().AlignCenter().Text(companyName.ToUpper()).FontSize(16).Bold();
                            header.Item().AlignCenter().Text("GENERAL LEDGER STATEMENT").FontSize(12).Bold();
                            header.Item().AlignCenter().Text($"Account: {account.AccNo} - {account.Glaccname}").FontSize(10);
                            header.Item().AlignCenter().Text($"Period: {startDate:dd/MM/yyyy} to {endDate:dd/MM/yyyy}").FontSize(10);
                            header.Item().AlignCenter().Text($"Opening Balance: {openingBalance:N2}").FontSize(10).Bold();
                            header.Item().AlignCenter().Text($"Printed By: {printedBy} On: {DateTime.Now:dd-MMM-yyyy HH:mm}").FontSize(8).Italic();
                            header.Item().PaddingTop(0.3f, Unit.Centimetre).LineHorizontal(0.5f);
                            header.Item().PaddingBottom(0.5f, Unit.Centimetre);
                        });

                        page.Content().Column(contentCol =>
                        {
                            // Summary Statistics
                            contentCol.Item().Table(summaryTable =>
                            {
                                summaryTable.ColumnsDefinition(cols =>
                                {
                                    cols.RelativeColumn(1);
                                    cols.RelativeColumn(1);
                                    cols.RelativeColumn(1);
                                    cols.RelativeColumn(1);
                                });

                                summaryTable.Cell().Border(0.2f).Background("#e8f4f8").Padding(4).Text("Total Debits:").Bold().FontSize(8);
                                summaryTable.Cell().Border(0.2f).Padding(4).AlignRight().Text($"{periodDebit:N2}").FontSize(8);
                                summaryTable.Cell().Border(0.2f).Background("#e8f4f8").Padding(4).Text("Total Credits:").Bold().FontSize(8);
                                summaryTable.Cell().Border(0.2f).Padding(4).AlignRight().Text($"{periodCredit:N2}").FontSize(8);

                                summaryTable.Cell().Border(0.2f).Background("#e8f4f8").Padding(4).Text("Transactions:").Bold().FontSize(8);
                                summaryTable.Cell().Border(0.2f).Padding(4).AlignCenter().Text(transactions.Count.ToString()).FontSize(8);
                                summaryTable.Cell().Border(0.2f).Background("#e8f4f8").Padding(4).Text("Closing Balance:").Bold().FontSize(8);
                                summaryTable.Cell().Border(0.2f).Padding(4).AlignRight().Text($"{closingBalance:N2}").FontSize(8).Bold();
                            });

                            contentCol.Item().PaddingTop(0.5f, Unit.Centimetre);

                            // Transactions Table
                            contentCol.Item().Table(table =>
                            {
                                table.ColumnsDefinition(cols =>
                                {
                                    cols.RelativeColumn(0.8f);   // Date
                                    cols.RelativeColumn(1.0f);   // Transaction No
                                    cols.RelativeColumn(2.0f);   // Description
                                    cols.RelativeColumn(0.8f);   // Member No
                                    cols.RelativeColumn(1.0f);   // Debit
                                    cols.RelativeColumn(1.0f);   // Credit
                                    cols.RelativeColumn(1.2f);   // Balance
                                    cols.RelativeColumn(0.8f);   // Source
                                });

                                table.Header(header =>
                                {
                                    header.Cell().Border(0.2f).Background("#343a40").Padding(4).AlignCenter()
                                        .Text("Date").FontColor(Colors.White).Bold().FontSize(7);
                                    header.Cell().Border(0.2f).Background("#343a40").Padding(4).AlignCenter()
                                        .Text("Transaction No").FontColor(Colors.White).Bold().FontSize(7);
                                    header.Cell().Border(0.2f).Background("#343a40").Padding(4).AlignCenter()
                                        .Text("Description").FontColor(Colors.White).Bold().FontSize(7);
                                    header.Cell().Border(0.2f).Background("#343a40").Padding(4).AlignCenter()
                                        .Text("Member No").FontColor(Colors.White).Bold().FontSize(7);
                                    header.Cell().Border(0.2f).Background("#343a40").Padding(4).AlignCenter()
                                        .Text("Debit").FontColor(Colors.White).Bold().FontSize(7);
                                    header.Cell().Border(0.2f).Background("#343a40").Padding(4).AlignCenter()
                                        .Text("Credit").FontColor(Colors.White).Bold().FontSize(7);
                                    header.Cell().Border(0.2f).Background("#343a40").Padding(4).AlignCenter()
                                        .Text("Balance").FontColor(Colors.White).Bold().FontSize(7);
                                    header.Cell().Border(0.2f).Background("#343a40").Padding(4).AlignCenter()
                                        .Text("Source").FontColor(Colors.White).Bold().FontSize(7);
                                });

                                foreach (var t in transactions)
                                {
                                    table.Cell().Border(0.2f).Padding(4).AlignCenter().Text(t.TransactionDate.ToString("dd/MM/yyyy")).FontSize(7);
                                    table.Cell().Border(0.2f).Padding(4).Text(t.TransactionNo ?? "-").FontSize(7);
                                    table.Cell().Border(0.2f).Padding(4).Text(t.TransactionRemarks ?? "").FontSize(7);
                                    table.Cell().Border(0.2f).Padding(4).Text(t.MemberNo ?? "-").FontSize(7);
                                    table.Cell().Border(0.2f).Padding(4).AlignRight().Text($"{t.DebitAmount:N2}").FontSize(7);
                                    table.Cell().Border(0.2f).Padding(4).AlignRight().Text($"{t.CreditAmount:N2}").FontSize(7);
                                    table.Cell().Border(0.2f).Padding(4).AlignRight().Text($"{t.RunningBalance:N2}").FontSize(7);
                                    table.Cell().Border(0.2f).Padding(4).AlignCenter().Text(t.Source ?? "GL").FontSize(7);
                                }
                            });
                        });

                        page.Footer()
                            .AlignCenter()
                            .Text(x =>
                            {
                                x.DefaultTextStyle(t => t.FontSize(8));
                                x.Span("Page ");
                                x.CurrentPageNumber();
                                x.Span(" of ");
                                x.TotalPages();
                                x.Span($" | Generated: {DateTime.Now:dd/MM/yyyy HH:mm:ss}");
                            });
                    });
                }).GeneratePdf(stream);

                return File(stream.ToArray(), "application/pdf", $"GL_Statement_{accountNo}_{startDate:yyyyMMdd}_{endDate:yyyyMMdd}.pdf");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error generating PDF");
                TempData["Error"] = $"Error generating PDF: {ex.Message}";
                return RedirectToAction(nameof(Index));
            }
        }

        // ===============================
        // GET: /GLInquiry/ExportToExcel
        // ===============================
        [HttpGet("ExportToExcel")]
        public async Task<IActionResult> ExportToExcel(string accountNo, DateTime startDate, DateTime endDate)
        {
            try
            {
                var companyCode = GetCompanyCode();
                var companyName = GetCompanyName();

                var account = await _context.GlSetup
                    .FirstOrDefaultAsync(x => x.AccNo == accountNo
                                           && x.CompanyCode == companyCode);

                if (account == null)
                    return NotFound();

                var transactions = await GetAllAccountTransactions(
                    accountNo, startDate, endDate, companyCode);

                var openingBalance = await CalculateAccountBalance(
                    accountNo, startDate.AddDays(-1), companyCode);

                // Calculate running balance
                decimal runningBalance = openingBalance;
                foreach (var t in transactions)
                {
                    if (account.Normalbal == "DR")
                    {
                        runningBalance += t.DebitAmount - t.CreditAmount;
                    }
                    else
                    {
                        runningBalance += t.CreditAmount - t.DebitAmount;
                    }
                    t.RunningBalance = runningBalance;
                }

                var periodDebit = transactions.Sum(x => x.DebitAmount);
                var periodCredit = transactions.Sum(x => x.CreditAmount);
                decimal closingBalance = runningBalance;

                using var workbook = new ClosedXML.Excel.XLWorkbook();
                var worksheet = workbook.Worksheets.Add("GL Statement");
                int currentRow = 1;

                // Company Header
                worksheet.Cell(currentRow, 1).Value = companyName.ToUpper();
                worksheet.Range(currentRow, 1, currentRow, 8).Merge();
                worksheet.Cell(currentRow, 1).Style.Font.SetBold().Font.FontSize = 18;
                worksheet.Cell(currentRow, 1).Style.Alignment.SetHorizontal(ClosedXML.Excel.XLAlignmentHorizontalValues.Center);
                currentRow += 2;

                // Report Title
                worksheet.Cell(currentRow, 1).Value = "GENERAL LEDGER STATEMENT";
                worksheet.Range(currentRow, 1, currentRow, 8).Merge();
                worksheet.Cell(currentRow, 1).Style.Font.SetBold().Font.FontSize = 14;
                worksheet.Cell(currentRow, 1).Style.Alignment.SetHorizontal(ClosedXML.Excel.XLAlignmentHorizontalValues.Center);
                currentRow++;

                // Account Info
                worksheet.Cell(currentRow, 1).Value = $"Account: {account.AccNo} - {account.Glaccname}";
                worksheet.Range(currentRow, 1, currentRow, 8).Merge();
                worksheet.Cell(currentRow, 1).Style.Font.SetBold().Font.FontSize = 12;
                currentRow++;

                worksheet.Cell(currentRow, 1).Value = $"Period: {startDate:dd/MM/yyyy} to {endDate:dd/MM/yyyy}";
                worksheet.Range(currentRow, 1, currentRow, 8).Merge();
                currentRow++;

                worksheet.Cell(currentRow, 1).Value = $"Opening Balance: {openingBalance:N2}";
                worksheet.Range(currentRow, 1, currentRow, 8).Merge();
                worksheet.Cell(currentRow, 1).Style.Font.SetBold();
                currentRow += 2;

                // Headers
                string[] headers = { "Date", "Transaction No", "Description", "Member No", "Debit", "Credit", "Balance", "Source" };
                for (int i = 0; i < headers.Length; i++)
                {
                    worksheet.Cell(currentRow, i + 1).Value = headers[i];
                    worksheet.Cell(currentRow, i + 1).Style.Font.SetBold();
                    worksheet.Cell(currentRow, i + 1).Style.Fill.SetBackgroundColor(ClosedXML.Excel.XLColor.LightGray);
                    worksheet.Cell(currentRow, i + 1).Style.Border.OutsideBorder = ClosedXML.Excel.XLBorderStyleValues.Thin;
                    worksheet.Cell(currentRow, i + 1).Style.Alignment.SetHorizontal(ClosedXML.Excel.XLAlignmentHorizontalValues.Center);
                }
                currentRow++;

                // Data rows
                foreach (var t in transactions)
                {
                    worksheet.Cell(currentRow, 1).Value = t.TransactionDate.ToString("dd/MM/yyyy");
                    worksheet.Cell(currentRow, 2).Value = t.TransactionNo ?? "-";
                    worksheet.Cell(currentRow, 3).Value = t.TransactionRemarks ?? "";
                    worksheet.Cell(currentRow, 4).Value = t.MemberNo ?? "-";
                    worksheet.Cell(currentRow, 5).Value = t.DebitAmount;
                    worksheet.Cell(currentRow, 5).Style.NumberFormat.Format = "#,##0.00";
                    worksheet.Cell(currentRow, 6).Value = t.CreditAmount;
                    worksheet.Cell(currentRow, 6).Style.NumberFormat.Format = "#,##0.00";
                    worksheet.Cell(currentRow, 7).Value = t.RunningBalance;
                    worksheet.Cell(currentRow, 7).Style.NumberFormat.Format = "#,##0.00";
                    worksheet.Cell(currentRow, 8).Value = t.Source ?? "GL";
                    currentRow++;
                }

                // Totals
                currentRow++;
                worksheet.Cell(currentRow, 4).Value = "TOTALS:";
                worksheet.Cell(currentRow, 4).Style.Font.SetBold();
                worksheet.Cell(currentRow, 5).Value = periodDebit;
                worksheet.Cell(currentRow, 5).Style.Font.SetBold();
                worksheet.Cell(currentRow, 5).Style.NumberFormat.Format = "#,##0.00";
                worksheet.Cell(currentRow, 6).Value = periodCredit;
                worksheet.Cell(currentRow, 6).Style.Font.SetBold();
                worksheet.Cell(currentRow, 6).Style.NumberFormat.Format = "#,##0.00";
                worksheet.Cell(currentRow, 7).Value = closingBalance;
                worksheet.Cell(currentRow, 7).Style.Font.SetBold();
                worksheet.Cell(currentRow, 7).Style.NumberFormat.Format = "#,##0.00";

                currentRow += 2;
                worksheet.Cell(currentRow, 1).Value = $"Report Generated: {DateTime.Now:dd/MM/yyyy HH:mm:ss}";
                worksheet.Range(currentRow, 1, currentRow, 8).Merge();
                worksheet.Cell(currentRow, 1).Style.Font.Italic = true;

                worksheet.Columns().AdjustToContents();

                using var stream = new MemoryStream();
                workbook.SaveAs(stream);
                return File(stream.ToArray(),
                    "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                    $"GL_Statement_{accountNo}_{startDate:yyyyMMdd}_{endDate:yyyyMMdd}.xlsx");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error exporting to Excel");
                TempData["Error"] = $"Error exporting to Excel: {ex.Message}";
                return RedirectToAction(nameof(Index));
            }
        }
    }
}
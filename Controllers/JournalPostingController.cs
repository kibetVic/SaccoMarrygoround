using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using SACCOBlockChainSystem.Data;
using SACCOBlockChainSystem.Models;
using SACCOBlockChainSystem.Models.ViewModels;
using SACCOBlockChainSystem.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace SACCOBlockChainSystem.Controllers
{
    [Authorize]
    [Route("Journal")]
    public class JournalPostingController : Controller
    {
        private readonly ApplicationDbContext _context;
        private readonly ILogger<JournalPostingController> _logger;
        private readonly IBlockchainService _blockchainService;

        public JournalPostingController(
            ApplicationDbContext context,
            ILogger<JournalPostingController> logger,
            IBlockchainService blockchainService)
        {
            _context = context;
            _logger = logger;
            _blockchainService = blockchainService;
        }

        // ===============================
        // GET: /Journal
        // ===============================
        [HttpGet("")]
        public async Task<IActionResult> Index(string? voucherNo)
        {
            var companyCode = User.FindFirst("CompanyCode")?.Value ?? "001";

            var accounts = await _context.GlSetup
                .Where(x => x.Status == true && x.CompanyCode == companyCode)
                .ToListAsync();

            ViewBag.Accounts = accounts;
            ViewBag.CompanyCode = companyCode;
            ViewBag.CompanyName = User.FindFirst("CompanyName")?.Value ?? "Main SACCO";

            var model = new JournalEntryViewModel
            {
                VoucherNo = voucherNo ?? await GenerateVoucherNumberAsync(),
                VoucherDate = DateTime.Now,
                CompanyCode = companyCode,
                AuditId = User.Identity?.Name ?? "SYSTEM",
                AuditDate = DateTime.Now
            };

            if (!string.IsNullOrEmpty(voucherNo))
            {
                var journalEntries = await _context.Journals
                    .Where(x => x.VNO == voucherNo && x.CompanyCode == companyCode)
                    .ToListAsync();

                model.Details = journalEntries.Select(x => new JournalDetailViewModel
                {
                    AccountNo = x.ACCNO,
                    AccountName = x.NAME,
                    Narration = x.NARATION,
                    Debit = x.TRANSTYPE == "DR" ? x.AMOUNT ?? 0 : 0,
                    Credit = x.TRANSTYPE == "CR" ? x.AMOUNT ?? 0 : 0,
                    Posted = x.POSTED
                }).ToList();

                model.Posted = journalEntries.FirstOrDefault()?.POSTED ?? false;
                model.PostedDate = journalEntries.FirstOrDefault()?.POSTEDDATE ?? DateTime.MinValue;
            }

            return View(model);
        }


        // ===============================
        // GET: /Journal/List 
        // ===============================
        [HttpGet("List")]
        public async Task<IActionResult> List(
            DateTime? fromDate,
            DateTime? toDate,
            string? memberNo,string? loanNo,string? status = "Draft")
        {
            try
            {
                var companyCode = User.FindFirst("CompanyCode")?.Value ?? "001";

                var query = _context.Journals
                    .Where(x => x.CompanyCode == companyCode)
                    // ✅ FILTER: Only include DR or CR transaction types
                    .Where(x => x.TRANSTYPE == "DR" || x.TRANSTYPE == "CR")
                    .GroupBy(x => x.VNO)
                    .Select(g => new
                    {
                        VoucherNo = g.Key,
                        VoucherDate = g.OrderBy(x => x.JVID).Select(x => x.TRANSDATE).FirstOrDefault(),
                        Description = g.OrderBy(x => x.JVID).Select(x => x.NARATION).FirstOrDefault(),
                        MemberNo = g.OrderBy(x => x.JVID).Select(x => x.MEMBERNO).FirstOrDefault(),
                        LoanNo = g.OrderBy(x => x.JVID).Select(x => x.Loanno).FirstOrDefault(),
                        TotalDebit = g.Where(x => x.TRANSTYPE == "DR").Sum(x => x.AMOUNT ?? 0),
                        TotalCredit = g.Where(x => x.TRANSTYPE == "CR").Sum(x => x.AMOUNT ?? 0),
                        EntryCount = g.Count(),
                        Posted = g.OrderBy(x => x.JVID).Select(x => x.POSTED).FirstOrDefault(),
                        PostedDate = g.OrderBy(x => x.JVID).Select(x => x.POSTEDDATE).FirstOrDefault(),
                        CreatedBy = g.OrderBy(x => x.JVID).Select(x => x.AUDITID).FirstOrDefault(),
                        CreatedDate = g.OrderBy(x => x.JVID).Select(x => x.AUDITDATE).FirstOrDefault(),
                        BlockchainTxId = g.OrderBy(x => x.JVID).Select(x => x.BlockchainTxId).FirstOrDefault()
                    });

                // Apply status filter
                if (status?.ToLower() == "draft" || status?.ToLower() == "unposted")
                {
                    query = query.Where(x => x.Posted == false);
                }
                else if (status?.ToLower() == "posted")
                {
                    query = query.Where(x => x.Posted == true);
                }

                // Apply date filters
                if (fromDate.HasValue)
                    query = query.Where(x => x.VoucherDate >= fromDate);

                if (toDate.HasValue)
                    query = query.Where(x => x.VoucherDate <= toDate);

                // Apply member filter
                if (!string.IsNullOrEmpty(memberNo))
                    query = query.Where(x => x.MemberNo == memberNo);

                // Apply loan filter
                if (!string.IsNullOrEmpty(loanNo))
                    query = query.Where(x => x.LoanNo == loanNo);

                var vouchers = await query
                    .OrderByDescending(x => x.VoucherDate)
                    .ThenByDescending(x => x.VoucherNo)
                    .ToListAsync();

                ViewBag.CompanyCode = companyCode;
                ViewBag.CompanyName = User.FindFirst("CompanyName")?.Value ?? "Main SACCO";
                ViewBag.CurrentStatus = status;

                return View(vouchers);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading journal list");
                TempData["Error"] = $"Error loading journals: {ex.Message}";
                return View(new List<dynamic>());
            }
        }

        // ===============================
        // GET: /Journal/Edit
        // ===============================
        [HttpGet("Edit")]
        [HttpGet("Edit/{voucherNo}")]
        public async Task<IActionResult> Edit(string voucherNo)
        {
            if (string.IsNullOrEmpty(voucherNo))
            {
                return NotFound("Voucher number is required.");
            }

            try
            {
                var journals = await _context.Journals
                    .Where(x => x.VNO == voucherNo)
                    .OrderBy(x => x.TRANSTYPE)
                    .ToListAsync();

                if (!journals.Any())
                {
                    return NotFound($"Journal with voucher number {voucherNo} not found.");
                }

                var firstJournal = journals.First();

                if (firstJournal.POSTED)
                {
                    TempData["Info"] = "This journal is already posted and cannot be edited.";
                    return RedirectToAction("View", new { voucherNo });
                }

                var companyCode = User.FindFirst("CompanyCode")?.Value ?? "001";

                ViewBag.Accounts = await _context.GlSetup
                    .Where(x => x.Status == true && x.CompanyCode == companyCode)
                    .OrderBy(x => x.AccNo)
                    .ToListAsync();

                ViewBag.CompanyCode = companyCode;
                ViewBag.CompanyName = User.FindFirst("CompanyName")?.Value ?? "Main SACCO";

                var model = new JournalEntryViewModel
                {
                    VoucherNo = voucherNo,
                    VoucherDate = firstJournal.TRANSDATE ?? DateTime.Now,
                    Description = firstJournal.NARATION,
                    MemberNo = firstJournal.MEMBERNO,
                    LoanNo = firstJournal.Loanno,
                    CompanyCode = firstJournal.CompanyCode,
                    TransactionNo = firstJournal.Transactionno,
                    AuditId = firstJournal.AUDITID,
                    AuditDate = firstJournal.AUDITDATE,
                    Posted = firstJournal.POSTED,
                    PostedDate = firstJournal.POSTEDDATE ?? DateTime.MinValue,
                    Details = journals.Select(j => new JournalDetailViewModel
                    {
                        AccountNo = j.ACCNO ?? "",
                        AccountName = j.NAME,
                        Narration = j.NARATION,
                        ShareType = j.SHARETYPE,
                        Debit = j.TRANSTYPE == "DR" ? j.AMOUNT ?? 0 : 0,
                        Credit = j.TRANSTYPE == "CR" ? j.AMOUNT ?? 0 : 0
                    }).ToList()
                };

                return View("Index", model);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error editing journal {voucherNo}");
                TempData["Error"] = $"Error loading journal: {ex.Message}";
                return RedirectToAction("List");
            }
        }

        // ===============================
        // GET: /Journal/View
        // ===============================
        [HttpGet("View")]
        [HttpGet("View/{voucherNo}")]
        public async Task<IActionResult> View(string voucherNo)
        {
            if (string.IsNullOrEmpty(voucherNo))
            {
                return NotFound("Voucher number is required.");
            }

            try
            {
                var journals = await _context.Journals
                    .Where(x => x.VNO == voucherNo)
                    .OrderBy(x => x.TRANSTYPE)
                    .ToListAsync();

                if (!journals.Any())
                {
                    return NotFound($"Journal with voucher number {voucherNo} not found.");
                }

                var companyCode = User.FindFirst("CompanyCode")?.Value ?? "001";

                ViewBag.Accounts = await _context.GlSetup
                    .Where(x => x.Status == true && x.CompanyCode == companyCode)
                    .OrderBy(x => x.AccNo)
                    .ToListAsync();

                ViewBag.CompanyCode = companyCode;
                ViewBag.CompanyName = User.FindFirst("CompanyName")?.Value ?? "Main SACCO";

                var firstJournal = journals.First();
                var model = new JournalEntryViewModel
                {
                    VoucherNo = voucherNo,
                    VoucherDate = firstJournal.TRANSDATE ?? DateTime.Now,
                    Description = firstJournal.NARATION,
                    MemberNo = firstJournal.MEMBERNO,
                    LoanNo = firstJournal.Loanno,
                    CompanyCode = firstJournal.CompanyCode,
                    TransactionNo = firstJournal.Transactionno,
                    AuditId = firstJournal.AUDITID,
                    AuditDate = firstJournal.AUDITDATE,
                    Posted = firstJournal.POSTED,
                    PostedDate = firstJournal.POSTEDDATE ?? DateTime.MinValue,
                    Details = journals.Select(j => new JournalDetailViewModel
                    {
                        AccountNo = j.ACCNO ?? "",
                        AccountName = j.NAME,
                        Narration = j.NARATION,
                        ShareType = j.SHARETYPE,
                        Debit = j.TRANSTYPE == "DR" ? j.AMOUNT ?? 0 : 0,
                        Credit = j.TRANSTYPE == "CR" ? j.AMOUNT ?? 0 : 0
                    }).ToList()
                };

                return View("Index", model);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error viewing journal {voucherNo}");
                TempData["Error"] = $"Error loading journal: {ex.Message}";
                return RedirectToAction("List");
            }
        }

        // ===============================
        // POST: /Journal/Save
        // ===============================
        [HttpPost("Save")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Save([FromBody] JournalEntryViewModel model)
        {
            try
            {
                #region Validation
                if (!ModelState.IsValid)
                {
                    var errors = ModelState.Values
                        .SelectMany(v => v.Errors)
                        .Select(e => e.ErrorMessage)
                        .ToList();

                    return Json(new
                    {
                        success = false,
                        message = "Invalid journal data.",
                        errors = errors
                    });
                }

                if (model.Details == null || !model.Details.Any())
                    return Json(new { success = false, message = "Journal must have at least one line." });

                if (model.Details.Count < 2)
                    return Json(new { success = false, message = "Journal must have at least two lines (Debit and Credit)." });

                foreach (var detail in model.Details)
                {
                    if (string.IsNullOrEmpty(detail.AccountNo))
                        return Json(new { success = false, message = "Account number is required for all lines." });

                    if (detail.Debit < 0 || detail.Credit < 0)
                        return Json(new { success = false, message = "Debit and Credit amounts cannot be negative." });

                    if (detail.Debit == 0 && detail.Credit == 0)
                        return Json(new { success = false, message = "Each line must have either Debit or Credit amount." });

                    if (detail.Debit > 0 && detail.Credit > 0)
                        return Json(new { success = false, message = "A line cannot have both Debit and Credit amounts." });
                }
                #endregion

                #region Check for Existing Journal
                var existingJournal = await _context.Journals
                    .AnyAsync(x => x.VNO == model.VoucherNo);

                if (existingJournal)
                {
                    var oldEntries = await _context.Journals
                        .Where(x => x.VNO == model.VoucherNo)
                        .ToListAsync();

                    var oldListingEntries = await _context.JournalsListings
                        .Where(x => x.VoucherNo == model.VoucherNo)
                        .ToListAsync();

                    if (oldEntries.Any())
                    {
                        if (oldEntries.First().POSTED)
                        {
                            return Json(new
                            {
                                success = false,
                                message = "Cannot edit a posted journal. Please create a new one."
                            });
                        }

                        _context.Journals.RemoveRange(oldEntries);
                        _context.JournalsListings.RemoveRange(oldListingEntries);
                        await _context.SaveChangesAsync();
                    }
                }
                #endregion

                #region Prepare Journal Entries
                var companyCode = model.CompanyCode ?? User.FindFirst("CompanyCode")?.Value ?? "001";
                var auditUser = User.Identity?.Name ?? "SYSTEM";
                var now = DateTime.Now;

                if (string.IsNullOrEmpty(model.VoucherNo))
                {
                    model.VoucherNo = await GenerateVoucherNumberAsync();
                }

                var journals = new List<Journal>();
                var journalListings = new List<JournalsListing>();
                var detailList = model.Details.Where(d => d.Debit > 0 || d.Credit > 0).ToList();

                foreach (var d in detailList)
                {
                    if (string.IsNullOrEmpty(d.AccountName))
                    {
                        var account = await _context.GlSetup
                            .FirstOrDefaultAsync(x => x.AccNo == d.AccountNo);
                        d.AccountName = account?.Glaccname;
                    }

                    var amount = d.Debit > 0 ? d.Debit : d.Credit;
                    var transType = d.Debit > 0 ? "DR" : "CR";

                    journals.Add(new Journal
                    {
                        VNO = model.VoucherNo,
                        ACCNO = d.AccountNo,
                        NAME = d.AccountName,
                        NARATION = d.Narration ?? model.Description,
                        MEMBERNO = model.MemberNo ?? "SYSTEM",
                        SHARETYPE = d.ShareType ?? "CASH",
                        Loanno = model.LoanNo ?? "0",
                        AMOUNT = amount,
                        TRANSTYPE = transType,
                        TRANSDATE = model.VoucherDate,
                        AUDITID = auditUser,
                        AUDITDATE = now,
                        POSTED = false,
                        POSTEDDATE = DateTime.MinValue,
                        Transactionno = model.TransactionNo,
                        CompanyCode = companyCode
                    });

                    journalListings.Add(new JournalsListing
                    {
                        VoucherNo = model.VoucherNo,
                        AccountNo = d.AccountNo,
                        AccountName = d.AccountName,
                        Narration = d.Narration ?? model.Description,
                        MemberNo = model.MemberNo ?? "SYSTEM",
                        ShareType = d.ShareType ?? "CASH",
                        LoanNo = model.LoanNo ?? "0",
                        AmountDr = d.Debit > 0 ? d.Debit : (decimal?)null,
                        AmountCr = d.Credit > 0 ? d.Credit : (decimal?)null,
                        Amount = amount,
                        TransType = transType,
                        AuditId = auditUser,
                        TransDate = model.VoucherDate,
                        AuditDate = now,
                        Posted = false,
                        PostedDate = DateTime.MinValue,
                        TransactionNo = model.TransactionNo,
                        CompanyCode = companyCode
                    });
                }
                #endregion

                #region Validate Balance
                decimal totalDr = journals.Where(x => x.TRANSTYPE == "DR").Sum(x => x.AMOUNT ?? 0);
                decimal totalCr = journals.Where(x => x.TRANSTYPE == "CR").Sum(x => x.AMOUNT ?? 0);

                if (Math.Abs(totalDr - totalCr) > 0.01m)
                {
                    return Json(new
                    {
                        success = false,
                        message = $"Journal is not balanced! Debit: {totalDr:N2}, Credit: {totalCr:N2}",
                        totalDebit = totalDr,
                        totalCredit = totalCr,
                        difference = totalDr - totalCr
                    });
                }
                #endregion

                #region Save to Database
                await _context.Journals.AddRangeAsync(journals);
                await _context.JournalsListings.AddRangeAsync(journalListings);
                await _context.SaveChangesAsync();

                _logger.LogInformation($"Journal saved successfully. Voucher No: {model.VoucherNo}, Entries: {journals.Count}, DR: {totalDr:N2}, CR: {totalCr:N2}");
                #endregion

                return Json(new
                {
                    success = true,
                    message = "Journal saved successfully!",
                    voucherNo = model.VoucherNo,
                    entries = journals.Count,
                    totalDebit = totalDr,
                    totalCredit = totalCr,
                    isBalanced = true
                });
            }
            catch (DbUpdateException dbEx)
            {
                _logger.LogError(dbEx, $"Database error saving journal {model.VoucherNo}");
                var innerMessage = dbEx.InnerException?.Message ?? dbEx.Message;

                if (innerMessage.Contains("FOREIGN KEY"))
                {
                    return Json(new { success = false, message = "Invalid account number or reference." });
                }
                else if (innerMessage.Contains("duplicate"))
                {
                    return Json(new { success = false, message = "Duplicate entry detected. Please try again." });
                }

                return Json(new { success = false, message = $"Database error: {innerMessage}" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error saving journal {model.VoucherNo}");
                return Json(new
                {
                    success = false,
                    message = $"Error saving journal: {ex.Message}",
                    stackTrace = ex.StackTrace
                });
            }
        }

        // ===============================
        // POST: /Journal/ProcessAndCombine
        // ===============================
        [HttpPost("ProcessAndCombine")]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> ProcessAndCombine([FromBody] ProcessAndCombineViewModel model)
        {
            IDbContextTransaction? trx = null;

            try
            {
                #region Validation
                if (model == null)
                    return Json(new { success = false, message = "Invalid data." });

                _logger.LogInformation("===== PROCESS AND COMBINE JOURNAL =====");
                _logger.LogInformation($"VoucherNo: {model.VoucherNo}");
                _logger.LogInformation($"OriginalEntries count: {model.OriginalEntries?.Count ?? 0}");

                if (model.OriginalEntries == null || !model.OriginalEntries.Any())
                    return Json(new { success = false, message = "No entries provided." });

                trx = await _context.Database.BeginTransactionAsync();

                var existingJournals = await _context.Journals
                    .Where(x => x.VNO == model.VoucherNo && x.POSTED == false)
                    .ToListAsync();

                var existingListings = await _context.JournalsListings
                    .Where(x => x.VoucherNo == model.VoucherNo && x.Posted == false)
                    .ToListAsync();

                if (existingJournals.Any() || existingListings.Any())
                {
                    _logger.LogInformation($"Deleting {existingJournals.Count} existing journal entries and {existingListings.Count} listings for voucher {model.VoucherNo}");

                    if (existingJournals.Any())
                        _context.Journals.RemoveRange(existingJournals);

                    if (existingListings.Any())
                        _context.JournalsListings.RemoveRange(existingListings);

                    await _context.SaveChangesAsync();
                }

                decimal totalDebit = 0;
                decimal totalCredit = 0;

                foreach (var entry in model.OriginalEntries)
                {
                    _logger.LogInformation($"Entry - Account: {entry.AccountNo}, DR: {entry.Debit}, CR: {entry.Credit}");
                    totalDebit += entry.Debit;
                    totalCredit += entry.Credit;
                }

                _logger.LogInformation($"Total Debit: {totalDebit:N2}, Total Credit: {totalCredit:N2}");

                if (Math.Abs(totalDebit - totalCredit) > 0.01m)
                {
                    await trx.RollbackAsync();
                    return Json(new
                    {
                        success = false,
                        message = $"Entries not balanced. DR: {totalDebit:N2}, CR: {totalCredit:N2}"
                    });
                }
                #endregion

                var companyCode = model.CompanyCode ?? User.FindFirst("CompanyCode")?.Value ?? "001";
                var auditUser = User.Identity?.Name ?? "SYSTEM";
                var now = DateTime.Now;

                var journalsList = new List<Journal>();
                var listingsList = new List<JournalsListing>();

                foreach (var entry in model.OriginalEntries)
                {
                    var amount = entry.Debit > 0 ? entry.Debit : entry.Credit;
                    var transType = entry.Debit > 0 ? "DR" : "CR";

                    journalsList.Add(new Journal
                    {
                        VNO = model.VoucherNo,
                        ACCNO = entry.AccountNo,
                        NAME = entry.AccountName ?? entry.AccountNo,
                        NARATION = entry.Narration ?? model.Description,
                        MEMBERNO = model.MemberNo ?? "SYSTEM",
                        SHARETYPE = entry.ShareType ?? "CASH",
                        Loanno = model.LoanNo ?? "0",
                        AMOUNT = amount,
                        TRANSTYPE = transType,
                        TRANSDATE = DateTime.Now,
                        AUDITID = auditUser,
                        AUDITDATE = now,
                        POSTED = false,
                        POSTEDDATE = DateTime.MinValue,
                        Transactionno = GenerateTransactionNumber(),
                        CompanyCode = companyCode
                    });

                    listingsList.Add(new JournalsListing
                    {
                        VoucherNo = model.VoucherNo,
                        AccountNo = entry.AccountNo,
                        AccountName = entry.AccountName ?? entry.AccountNo,
                        Narration = entry.Narration ?? model.Description,
                        MemberNo = model.MemberNo ?? "SYSTEM",
                        ShareType = entry.ShareType ?? "CASH",
                        LoanNo = model.LoanNo ?? "0",
                        AmountDr = entry.Debit > 0 ? entry.Debit : (decimal?)null,
                        AmountCr = entry.Credit > 0 ? entry.Credit : (decimal?)null,
                        Amount = amount,
                        TransType = transType,
                        AuditId = auditUser,
                        TransDate = DateTime.Now,
                        AuditDate = now,
                        Posted = false,
                        PostedDate = DateTime.MinValue,
                        TransactionNo = GenerateTransactionNumber(),
                        CompanyCode = companyCode
                    });
                }

                await _context.Journals.AddRangeAsync(journalsList);
                await _context.JournalsListings.AddRangeAsync(listingsList);
                await _context.SaveChangesAsync();

                await trx.CommitAsync();

                _logger.LogInformation($"Successfully saved {model.OriginalEntries.Count} entries for voucher {model.VoucherNo}");

                return Json(new
                {
                    success = true,
                    message = "Entries saved successfully.",
                    voucherNo = model.VoucherNo,
                    totalDebit = totalDebit,
                    totalCredit = totalCredit,
                    entries = model.OriginalEntries.Count
                });
            }
            catch (Exception ex)
            {
                if (trx != null) await trx.RollbackAsync();
                _logger.LogError(ex, "Error saving journal entries");
                return Json(new
                {
                    success = false,
                    message = "Error saving entries: " + ex.Message
                });
            }
        }

        // ===============================
        // POST: /Journal/Post
        // ===============================
        [HttpPost("Post/{voucherNo}")]
        public async Task<IActionResult> Post(string voucherNo)
        {
            IDbContextTransaction? trx = null;

            try
            {
                if (string.IsNullOrWhiteSpace(voucherNo))
                    return Json(new { success = false, message = "Voucher number is required." });

                trx = await _context.Database.BeginTransactionAsync();

                // ============================================================
                // STEP 1: LOAD UNPOSTED JOURNALS
                // ============================================================
                var journals = await _context.Journals
                    .Where(x => x.VNO == voucherNo && !x.POSTED)
                    .OrderBy(x => x.JVID)
                    .ToListAsync();

                if (!journals.Any())
                    return Json(new { success = false, message = "Journal already posted or not found." });

                // ============================================================
                // STEP 2: CALCULATE BALANCE
                // ============================================================
                decimal totalDr = 0;
                decimal totalCr = 0;

                foreach (var j in journals)
                {
                    if (j.TRANSTYPE == "DR")
                        totalDr += j.AMOUNT ?? 0;
                    else
                        totalCr += j.AMOUNT ?? 0;
                }

                if (Math.Abs(totalDr - totalCr) > 0.01m)
                    return Json(new
                    {
                        success = false,
                        message = $"Journal not balanced. DR: {totalDr:N2}, CR: {totalCr:N2}"
                    });

                string companyCode = journals.FirstOrDefault()?.CompanyCode ?? "001";
                string auditUser = User.Identity?.Name ?? "SYSTEM";
                DateTime now = DateTime.Now;

                // ============================================================
                // STEP 3: GENERATE UNIQUE IDS
                // ============================================================
                string blockchainTxId = Guid.NewGuid().ToString();

                var drEntries = journals.Where(x => x.TRANSTYPE == "DR").ToList();
                var crEntries = journals.Where(x => x.TRANSTYPE == "CR").ToList();
                int maxEntries = Math.Min(drEntries.Count, crEntries.Count);

                // ============================================================
                // STEP 4: BUILD ALL ENTITIES IN MEMORY
                // ============================================================

                // 4a: GL Transactions List
                var glList = new List<Gltransaction>();

                // 4b: Updated Journals List (for posting)
                var updatedJournals = new List<Journal>();

                // 4c: Updated JournalsListings List
                var updatedListings = new List<JournalsListing>();

                // 4d: Blockchain Transaction (will be created by service)
                BlockchainTransaction blockchainTransaction = null;

                // 4e: Block
                Block newBlock = null;

                // 4f: Audit Trail
                AuditTrail auditTrail = null;

                // ============================================================
                // STEP 5: CREATE GL TRANSACTIONS
                // ============================================================
                for (int i = 0; i < maxEntries; i++)
                {
                    var dr = drEntries[i];
                    var cr = crEntries[i];

                    // Create GL Transaction with blockchain ID
                    var glTransaction = new Gltransaction
                    {
                        TransDate = now,
                        Amount = dr.AMOUNT ?? 0,
                        DrAccNo = dr.ACCNO,
                        CrAccNo = cr.ACCNO,
                        DocumentNo = voucherNo,
                        Source = "JOURNAL",
                        Temp = "JV",
                        CompanyCode = companyCode,
                        TransDescript = dr.NARATION ?? "Journal Entry",
                        AuditId = auditUser,
                        AuditTime = now,
                        TransactionNo = GenerateTransactionNumber(),
                        DocPosted = 1,
                        Module = "GL",
                        BlockchainTxId = blockchainTxId,
                        AuditDateTime = now
                    };

                    glList.Add(glTransaction);

                    // Update Journal record
                    dr.POSTED = true;
                    cr.POSTED = true;
                    dr.POSTEDDATE = now;
                    cr.POSTEDDATE = now;
                    dr.BlockchainTxId = blockchainTxId;
                    cr.BlockchainTxId = blockchainTxId;

                    updatedJournals.Add(dr);
                    updatedJournals.Add(cr);
                }

                // ============================================================
                // STEP 6: UPDATE JOURNALS LISTINGS
                // ============================================================
                var listings = await _context.JournalsListings
                    .Where(x => x.VoucherNo == voucherNo && !x.Posted)
                    .ToListAsync();

                foreach (var listing in listings)
                {
                    listing.Posted = true;
                    listing.PostedDate = now;
                    listing.BlockchainTxId = blockchainTxId;
                    updatedListings.Add(listing);
                }

                // ============================================================
                // STEP 7: CREATE BLOCKCHAIN TRANSACTION DATA
                // ============================================================
                var transactionData = new
                {
                    JournalVoucher = voucherNo,
                    MemberNo = journals.First().MEMBERNO,
                    TransactionDate = journals.First().TRANSDATE,
                    Narration = journals.First().NARATION,
                    TotalDebit = totalDr,
                    TotalCredit = totalCr,
                    EntryCount = maxEntries,
                    CompanyCode = companyCode,
                    PostedBy = auditUser,
                    PostedAt = now,
                    Entries = glList.Select(g => new
                    {
                        DrAccount = g.DrAccNo,
                        CrAccount = g.CrAccNo,
                        Amount = g.Amount,
                        Description = g.TransDescript
                    }),
                    Listings = listings.Select(l => new
                    {
                        AccountNo = l.AccountNo,
                        AccountName = l.AccountName,
                        AmountDr = l.AmountDr,
                        AmountCr = l.AmountCr,
                        Narration = l.Narration
                    })
                };

                // ============================================================
                // STEP 8: CREATE BLOCKCHAIN TRANSACTION
                // ⚠️ IMPORTANT: This saves to the database immediately!
                // ============================================================
                blockchainTransaction = await _blockchainService.CreateTransaction(
                    transactionType: "JOURNAL_POST",
                    memberNo: journals.First().MEMBERNO ?? "SYSTEM",
                    companyCode: companyCode,
                    amount: totalDr,
                    reference: voucherNo,
                    data: transactionData
                );

                // Update additional fields (NOT primary key)
                blockchainTransaction.OffChainReferenceId = voucherNo;

                // ============================================================
                // STEP 9: CREATE BLOCK
                // ============================================================
                string blockHash = GenerateBlockHash();
                var lastBlock = await _context.Blocks
                    .OrderByDescending(b => b.BlockId)
                    .FirstOrDefaultAsync();

                string previousHash = lastBlock?.BlockHash ?? "0".PadLeft(64, '0');

                newBlock = new Block
                {
                    BlockHash = blockHash,
                    PreviousHash = previousHash,
                    Timestamp = now,
                    Nonce = 0,
                    MerkleRoot = GenerateMerkleRoot(blockchainTransaction.DataHash),
                    Confirmed = true,
                    CreatedAt = now
                };

                // Link transaction to block
                blockchainTransaction.BlockHash = newBlock.BlockHash;
                blockchainTransaction.Status = "CONFIRMED";

                // ============================================================
                // STEP 10: CREATE AUDIT TRAIL
                // ============================================================
                auditTrail = new AuditTrail
                {
                    CompanyCode = companyCode,
                    UserId = auditUser,
                    UserName = auditUser,
                    ActionType = "JOURNAL_POST",
                    ActionDescription = $"Posted journal {voucherNo} with blockchain transaction",
                    TableName = "Journals, Gltransactions, JournalsListing",
                    RecordId = voucherNo,
                    OldValue = $"{{\"status\":\"DRAFT\",\"voucherNo\":\"{voucherNo}\"}}",
                    NewValue = $"{{\"status\":\"POSTED\",\"voucherNo\":\"{voucherNo}\",\"blockchainTxId\":\"{blockchainTransaction.TransactionId}\",\"blockHash\":\"{newBlock.BlockHash}\"}}",
                    IpAddress = HttpContext.Connection.RemoteIpAddress?.ToString(),
                    AuditTime = now,
                    Module = "JOURNAL",
                    BlockchainTxId = blockchainTransaction.TransactionId,
                    ExtraData = System.Text.Json.JsonSerializer.Serialize(new
                    {
                        transactionId = blockchainTransaction.TransactionId,
                        blockHash = newBlock.BlockHash,
                        totalDebit = totalDr,
                        totalCredit = totalCr,
                        entryCount = maxEntries,
                        voucherNo = voucherNo
                    })
                };

                // ============================================================
                // STEP 11: ADD/UPDATE ENTITIES TO CONTEXT
                // ⚠️ DO NOT Add blockchainTransaction - it's already in the database!
                // ============================================================

                // Add GL Transactions
                foreach (var gl in glList)
                {
                    _context.Gltransactions.Add(gl);
                }

                // Update Journals (already attached, but mark as modified)
                foreach (var journal in updatedJournals)
                {
                    _context.Journals.Update(journal);
                }

                // Update JournalsListings
                foreach (var listing in updatedListings)
                {
                    _context.JournalsListings.Update(listing);
                }

                // ✅ FIX: UPDATE the blockchain transaction (don't ADD it)
                _context.BlockchainTransactions.Update(blockchainTransaction);

                // Add Block
                _context.Blocks.Add(newBlock);

                // Add Audit Trail
                _context.AuditTrails.Add(auditTrail);

                // ============================================================
                // STEP 12: SINGLE SAVECHANGES
                // ============================================================
                await _context.SaveChangesAsync();

                // ============================================================
                // STEP 13: COMMIT TRANSACTION
                // ============================================================
                await trx.CommitAsync();

                _logger.LogInformation($"Journal posted successfully. Voucher: {voucherNo}, Blockchain Tx: {blockchainTransaction.TransactionId}, Block: {newBlock.BlockHash}");

                return Json(new
                {
                    success = true,
                    message = "Journal posted successfully with blockchain record",
                    voucherNo = voucherNo,
                    transactionNo = GenerateTransactionNumber(),
                    blockchainTxId = blockchainTransaction.TransactionId,
                    transactionId = blockchainTransaction.TransactionId,
                    blockHash = newBlock.BlockHash,
                    totalDebit = totalDr,
                    totalCredit = totalCr,
                    glEntryCount = glList.Count
                });
            }
            catch (Exception ex)
            {
                if (trx != null) await trx.RollbackAsync();
                _logger.LogError(ex, $"Error posting journal {voucherNo}");
                return Json(new { success = false, message = ex.Message });
            }
        }

        // ===============================
        // POST: /Journal/Delete
        // ===============================
        [HttpPost("Delete")]
        [HttpPost("Delete/{voucherNo}")]
        [ValidateAntiForgeryToken]
        //[Authorize(Roles = "Admin,SuperAdmin")]
        public async Task<IActionResult> Delete(string voucherNo)
        {
            if (string.IsNullOrEmpty(voucherNo))
            {
                return Json(new { success = false, message = "Voucher number is required." });
            }

            try
            {
                var journals = await _context.Journals
                    .Where(x => x.VNO == voucherNo)
                    .ToListAsync();

                var journalListings = await _context.JournalsListings
                    .Where(x => x.VoucherNo == voucherNo)
                    .ToListAsync();

                if (!journals.Any() && !journalListings.Any())
                {
                    return Json(new { success = false, message = "Journal not found." });
                }

                if ((journals.Any() && journals.First().POSTED) ||
                    (journalListings.Any() && journalListings.First().Posted))
                {
                    return Json(new { success = false, message = "Cannot delete posted journal!" });
                }

                if (journals.Any())
                    _context.Journals.RemoveRange(journals);

                if (journalListings.Any())
                    _context.JournalsListings.RemoveRange(journalListings);

                await _context.SaveChangesAsync();

                _logger.LogInformation($"Journal deleted successfully. Voucher No: {voucherNo}");
                return Json(new { success = true, message = "Journal deleted successfully!" });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, $"Error deleting journal {voucherNo}");
                return Json(new { success = false, message = $"Error deleting journal: {ex.Message}" });
            }
        }

        // ===============================
        // HELPERS
        // ===============================

        private string GenerateTransactionNumber()
        {
            var date = DateTime.Now.ToString("yyyyMMdd");
            var random = new Random();
            var randomPart = random.Next(1000, 9999);
            return $"TXN{date}{randomPart}";
        }

        private async Task<string> GenerateVoucherNumberAsync()
        {
            string companyCode = User.FindFirst("CompanyCode")?.Value ?? "001";

            var now = DateTime.Now;

            string day = now.Day.ToString("00");
            string month = now.Month.ToString("00");
            string year = now.ToString("yy");
            string time = now.ToString("HHmm");

            string prefix = $"JV{day}{month}{year}{time}";

            var last = await _context.Journals
                .Where(x => x.VNO!.StartsWith(prefix))
                .OrderByDescending(x => x.VNO)
                .Select(x => x.VNO)
                .FirstOrDefaultAsync();

            int seq = 1;

            if (last != null)
            {
                var parts = last.Split('-');
                if (parts.Length > 1 && int.TryParse(parts.Last(), out int n))
                {
                    seq = n + 1;
                }
            }

            return $"{prefix}{seq:D3}";
        }

        private string GenerateBlockHash()
        {
            using var sha256 = SHA256.Create();
            var input = $"{DateTime.Now.Ticks}{Guid.NewGuid()}";
            var bytes = sha256.ComputeHash(Encoding.UTF8.GetBytes(input));
            return BitConverter.ToString(bytes).Replace("-", "").ToLower();
        }

        private string GenerateMerkleRoot(string dataHash)
        {
            using var sha256 = SHA256.Create();
            var bytes = sha256.ComputeHash(Encoding.UTF8.GetBytes(dataHash));
            return BitConverter.ToString(bytes).Replace("-", "").ToLower();
        }

        // ===============================
        // GET: /Journal/All
        // Flat list of Journal lines (no grouping). Filter by VNO → only that voucher's lines.
        // Source of truth: Journals table ONLY.
        // ===============================
        [HttpGet("All")]
        public async Task<IActionResult> All(
            DateTime? fromDate = null,
            DateTime? toDate = null,
            string? memberNo = null,
            string? loanNo = null,
            string? voucherNo = null,
            string? accountNo = null,
            string? status = "All",
            int page = 1,
            int pageSize = 50)              // pageSize=0 → all rows in one page
        {
            try
            {
                var companyCode = User.FindFirst("CompanyCode")?.Value ?? "001";

                var baseQuery = _context.Journals
                    .Where(x => x.CompanyCode == companyCode)
                    .Where(x => x.TRANSTYPE == "DR" || x.TRANSTYPE == "CR");

                if (fromDate.HasValue)
                {
                    var from = fromDate.Value.Date;
                    baseQuery = baseQuery.Where(x => x.TRANSDATE >= from);
                }
                if (toDate.HasValue)
                {
                    var to = toDate.Value.Date.AddDays(1).AddTicks(-1);
                    baseQuery = baseQuery.Where(x => x.TRANSDATE <= to);
                }

                if (!string.IsNullOrWhiteSpace(memberNo))
                    baseQuery = baseQuery.Where(x => x.MEMBERNO == memberNo);

                if (!string.IsNullOrWhiteSpace(loanNo))
                    baseQuery = baseQuery.Where(x => x.Loanno == loanNo);

                if (!string.IsNullOrWhiteSpace(voucherNo))
                    baseQuery = baseQuery.Where(x => x.VNO != null && x.VNO.Contains(voucherNo));

                if (!string.IsNullOrWhiteSpace(accountNo))
                    baseQuery = baseQuery.Where(x => x.ACCNO == accountNo);

                if (!string.IsNullOrWhiteSpace(status))
                {
                    if (status.Equals("Draft", StringComparison.OrdinalIgnoreCase))
                        baseQuery = baseQuery.Where(x => x.POSTED == false);
                    else if (status.Equals("Posted", StringComparison.OrdinalIgnoreCase))
                        baseQuery = baseQuery.Where(x => x.POSTED == true);
                }

                // ---- Totals for header cards ----
                ViewBag.CountAll = await baseQuery.CountAsync();
                ViewBag.CountPosted = await baseQuery.CountAsync(x => x.POSTED == true);
                ViewBag.CountDraft = await baseQuery.CountAsync(x => x.POSTED != true);
                ViewBag.SumDebit = await baseQuery.Where(x => x.TRANSTYPE == "DR")
                                                    .SumAsync(x => (decimal?)x.AMOUNT ?? 0m);
                ViewBag.SumCredit = await baseQuery.Where(x => x.TRANSTYPE == "CR")
                                                    .SumAsync(x => (decimal?)x.AMOUNT ?? 0m);

                // ---- Pagination ----
                int effectivePageSize;
                if (pageSize <= 0) effectivePageSize = Math.Max(1, ViewBag.CountAll);
                else effectivePageSize = Math.Clamp(pageSize, 5, 500);

                var totalPages = (int)Math.Ceiling(ViewBag.CountAll / (double)effectivePageSize);
                if (totalPages < 1) totalPages = 1;
                page = Math.Max(1, Math.Min(page, totalPages));

                // ---- Flat, one-row-per-line, DESC by date then VNO then JVID ----
                var rows = await baseQuery
                    .OrderByDescending(x => x.TRANSDATE)
                    .ThenByDescending(x => x.VNO)
                    .ThenBy(x => x.JVID)
                    .Skip((page - 1) * effectivePageSize)
                    .Take(effectivePageSize)
                    .Select(x => new JournalRowDto
                    {
                        JVID = (int)x.JVID,                   // long -> int (safe for realistic ledger sizes)
                        LineId = (int)x.JVID,
                        VoucherNo = x.VNO ?? "",
                        VoucherDate = x.TRANSDATE ?? DateTime.MinValue,
                        Narration = x.NARATION ?? "",
                        MemberNo = x.MEMBERNO ?? "",
                        LoanNo = x.Loanno ?? "",
                        AccountNo = x.ACCNO ?? "",
                        AccountName = x.NAME ?? "",
                        Debit = x.TRANSTYPE == "DR" ? (x.AMOUNT ?? 0m) : 0m,
                        Credit = x.TRANSTYPE == "CR" ? (x.AMOUNT ?? 0m) : 0m,
                        TransType = x.TRANSTYPE ?? "",
                        Posted = x.POSTED,
                        PostedDate = x.POSTEDDATE,
                        CreatedBy = x.AUDITID ?? "",
                        CreatedDate = x.AUDITDATE,
                        BlockchainTxId = x.BlockchainTxId
                    })
                    .ToListAsync();

                // ---- ViewBag echo ----
                ViewBag.CompanyCode = companyCode;
                ViewBag.CompanyName = User.FindFirst("CompanyName")?.Value ?? "Main SACCO";
                ViewBag.FromDate = fromDate;
                ViewBag.ToDate = toDate;
                ViewBag.MemberNo = memberNo;
                ViewBag.LoanNo = loanNo;
                ViewBag.VoucherNo = voucherNo;
                ViewBag.AccountNo = accountNo;
                ViewBag.Status = status;
                ViewBag.CurrentPage = page;
                ViewBag.TotalPages = totalPages;
                ViewBag.PageSize = effectivePageSize;
                ViewBag.TotalItems = (int)ViewBag.CountAll;

                ViewBag.Accounts = await _context.GlSetup
                    .Where(a => a.Status == true && a.CompanyCode == companyCode)
                    .OrderBy(a => a.AccNo)
                    .Select(a => new { a.AccNo, a.Glaccname })
                    .ToListAsync();

                return View(rows);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error loading all journals");
                TempData["Error"] = $"Error loading journals: {ex.Message}";
                return View(new List<JournalRowDto>());
            }
        }
    }

    // ===============================
    // VIEW MODELS
    // ===============================
    public class OriginalEntryViewModel
    {
        public string AccountNo { get; set; } = string.Empty;
        public string? AccountName { get; set; }
        public string? Narration { get; set; }
        public decimal Debit { get; set; }
        public decimal Credit { get; set; }
        public string? ShareType { get; set; }
    }

    public class ProcessAndCombineViewModel
    {
        public string? VoucherNo { get; set; }
        public DateTime VoucherDate { get; set; }
        public string? Description { get; set; }
        public string? MemberNo { get; set; }
        public string? LoanNo { get; set; }
        public string? CompanyCode { get; set; }
        public List<OriginalEntryViewModel> OriginalEntries { get; set; } = new();
    }

    public class JournalRowDto
    {
        public int JVID { get; set; }
        public int LineId { get; set; }
        public string AccountNo { get; set; } = "";
        public string AccountName { get; set; } = "";
        public decimal Debit { get; set; }
        public decimal Credit { get; set; }
        public string TransType { get; set; } = "";
        public string VoucherNo { get; set; } = "";
        public DateTime TransDate { get; set; }
        public string Narration { get; set; } = "";
        public string MemberNo { get; set; } = "";
        public string LoanNo { get; set; } = "";
        public string ShareType { get; set; } = "";
        public decimal Amount { get; set; }
        public bool Posted { get; set; }
        public DateTime? PostedDate { get; set; }
        public string CreatedBy { get; set; } = "";
        public DateTime? CreatedDate { get; set; }
        public string? TransactionNo { get; set; }
        public string? BlockchainTxId { get; set; }
        public DateTime VoucherDate { get; internal set; }
    }
}
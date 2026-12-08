// Services/InquiryService.cs
using Microsoft.EntityFrameworkCore;
using SACCOBlockChainSystem.Data;
using SACCOBlockChainSystem.Models;
using SACCOBlockChainSystem.Models.DTOs;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace SACCOBlockChainSystem.Services
{
    public interface IInquiryService
    {
        Task<MemberInquiryResponseDTO> GetMemberInquiryAsync(string memberNo, string companyCode, string userId);
        Task<ShareInquiryResponseDTO> GetShareInquiryAsync(string memberNo, string companyCode, string userId);
        Task<LoanInquiryResponseDTO> GetLoanInquiryAsync(string memberNo, string companyCode, string userId);
        Task<TransactionInquiryResponseDTO> GetTransactionInquiryAsync(string memberNo, string companyCode, string userId);
        Task<MemberSearchResponseDTO> SearchMembersAsync(MemberSearchDTO searchDto, string companyCode, string userId);
        Task<LoanRepaymentHistoryDTO> GetLoanRepaymentHistoryAsync(string memberNo, string loanNo, string companyCode, string userId);
    }

    public class InquiryService : IInquiryService
    {
        private readonly ApplicationDbContext _context;

        public InquiryService(ApplicationDbContext context)
        {
            _context = context;
        }


        public async Task<MemberInquiryResponseDTO> GetMemberInquiryAsync(string memberNo, string companyCode, string userId)
        {
            var member = await _context.Members
                .Include(m => m.NextOfKeens)
                .FirstOrDefaultAsync(m => m.MemberNo == memberNo && m.CompanyCode == companyCode);

            if (member == null)
                throw new Exception($"Member {memberNo} not found");

            // ============================================================
            // SOURCE OF TRUTH: reuse Share Inquiry aggregation
            // (same method the Share Inquiry screen uses -> guaranteed match)
            // ============================================================
            ShareInquiryResponseDTO? shareData = null;
            try
            {
                shareData = await GetShareInquiryAsync(memberNo, companyCode, userId);
            }
            catch
            {
                // Share inquiry may throw for members with no share records;
                // treat as "no shares" instead of blowing up MemberDetails.
                shareData = null;
            }

            // ============================================================
            // SHARE BALANCES BY TYPE — straight from Share Inquiry summaries
            // Each SharesCode appears ONCE with its current balance.
            // ============================================================
            var shareBalances = (shareData?.ShareTypeSummaries ?? new List<ShareTypeSummaryDTO>())
                .GroupBy(s => s.SharesCode ?? "N/A")
                .Select(g =>
                {
                    var first = g.First();
                    return new ShareBalanceByTypeDTO
                    {
                        SharesCode = g.Key,
                        SharesType = first.SharesType ?? "Unknown",
                        // Amount = current balance for that share code
                        Balance = g.Sum(s => s.TotalAmount)
                    };
                })
                .OrderByDescending(s => s.Balance)
                .ToList();

            // ============================================================
            // TOTAL CONTRIBUTIONS = sum of per-code current balances
            // (identical to TotalShareBalance on Share Inquiry screen)
            // ============================================================
            decimal totalContributions = shareData?.TotalShareBalance
                                         ?? shareBalances.Sum(s => s.Balance);

            // ============================================================
            // LOAN BALANCE / COUNTS (unchanged)
            // ============================================================
            var loanBalance = await _context.Loanbal
                .Where(l => l.MemberNo == memberNo && l.Companycode == companyCode && !l.Cleared)
                .SumAsync(l => (l.Balance + l.IntrOwed + l.Penalty));

            var activeLoans = await _context.Loans
                .Where(l => l.MemberNo == memberNo && l.CompanyCode == companyCode && l.Status != (int?)Status.Closed)
                .CountAsync();

            var totalTransactions = await _context.Transactions
                .Where(t => t.CompanyCode == companyCode && t.TransactionNo != null)
                .Join(_context.Contribs.Where(c => c.MemberNo == memberNo),
                    t => t.TransactionNo,
                    c => c.TransactionNo,
                    (t, c) => t)
                .CountAsync();

            return new MemberInquiryResponseDTO
            {
                MemberNo = member.MemberNo,
                FullName = $"{member.Surname} {member.OtherNames}".Trim(),
                IdNo = member.Idno,
                PhoneNo = member.PhoneNo ?? member.MobileNo,
                Email = member.Email ?? member.EmailAddress,
                Gender = member.Sex,
                DateOfBirth = member.Dob,
                Age = member.Age,
                Station = member.Station,
                Department = member.Dept,
                Employer = member.Employer,
                MembershipType = member.MembershipType,
                DateJoined = member.ApplicDate,
                Status = member.Status == 1 ? "Active" : "Inactive",
                IsActive = member.Status == 1,
                TotalContributions = totalContributions,
                TotalLoanBalance = loanBalance,
                ActiveLoansCount = activeLoans,
                TotalTransactions = totalTransactions,
                ShareBalances = shareBalances,
                NextOfKeens = member.NextOfKeens.Select(n => new NextOfKeenSummaryDTO
                {
                    FullName = n.FullName,
                    Relationship = n.Relationship,
                    PhoneNo = n.PhoneNo,
                    IsPrimary = n.IsPrimary,
                    BenefitPercentage = n.BenefitPercentage ?? 0
                }).ToList(),
                InquiryTimestamp = DateTime.Now,
                InquiredBy = userId
            };
        }

        public async Task<ShareInquiryResponseDTO> GetShareInquiryAsync(string memberNo, string companyCode, string userId)
        {
            // ============================================================
            // STEP 1: Load member
            // ============================================================
            var member = await _context.Members
                .FirstOrDefaultAsync(m => m.MemberNo == memberNo && m.CompanyCode == companyCode);

            if (member == null)
            {
                throw new Exception($"Member {memberNo} not found");
            }

            // ============================================================
            // STEP 2: Load valid (active) share types for this company
            //         with their full metadata so we can classify them.
            // ============================================================
            var validShareTypes = await _context.Sharetypes
                .Where(st => st.CompanyCode == companyCode)
                .ToListAsync();

            var validCodes = validShareTypes.Select(s => s.SharesCode).ToList();

            var shareTypeLookup = validShareTypes
                .GroupBy(s => s.SharesCode)
                .ToDictionary(g => g.Key, g => g.First());

            // ============================================================
            // STEP 3: PRIMARY SOURCE = Contribs
            // ============================================================
            var contribs = await _context.Contribs
                .Where(c => c.MemberNo == memberNo
                         && c.CompanyCode == companyCode
                         && c.Sharescode != null
                         && validCodes.Contains(c.Sharescode))
                .OrderBy(c => c.ContrDate)
                .ToListAsync();

            // ============================================================
            // STEP 4: Optional breakdown — ContribShares keyed by TransactionNo
            // ============================================================
            var contribSharesByTxnNo = new Dictionary<string, ContribShare>();
            var contribSharesList = await _context.ContribShares
                .Where(cs => cs.MemberNo == memberNo
                          && cs.CompanyCode == companyCode
                          && cs.Sharescode != null
                          && validCodes.Contains(cs.Sharescode))
                .ToListAsync();

            foreach (var cs in contribSharesList)
            {
                if (!string.IsNullOrEmpty(cs.TransactionNo) && !contribSharesByTxnNo.ContainsKey(cs.TransactionNo))
                {
                    contribSharesByTxnNo[cs.TransactionNo] = cs;
                }
            }

            // ============================================================
            // STEP 5: Group Contribs by SharesCode → one summary row per share type
            // ============================================================
            var shareTypeSummaries = new Dictionary<string, ShareTypeSummaryDTO>();

            foreach (var c in contribs)
            {
                var code = c.Sharescode!;
                var amount = c.Amount ?? 0;

                // ---------- ensure summary row exists ----------
                if (!shareTypeSummaries.TryGetValue(code, out var summary))
                {
                    var st = shareTypeLookup.TryGetValue(code, out var s) ? s : null;
                    var category = st != null
                        ? DetermineContributionType(st, new ContributionDTO { SharesCode = code })
                        : "UNKNOWN";

                    summary = new ShareTypeSummaryDTO
                    {
                        SharesCode = code,
                        SharesType = st?.SharesType ?? code,
                        Category = category,
                        IsMainShares = st?.IsMainShares ?? false,
                        IsShareCapital = st?.Issharecapital ?? false,
                        Withdrawable = st?.Withdrawable ?? false,
                        UsedToGuarantee = st?.UsedToGuarantee ?? false,
                        UsedToOffset = st?.UsedToOffset ?? false,
                        Priority = st?.Priority ?? int.MaxValue,
                        Transactions = new List<ShareTransactionDetailDTO>()
                    };
                    shareTypeSummaries[code] = summary;
                }

                // ---------- split the amount into the correct bucket ----------
                // We only ever populate the column that matches this share type's category.
                // Everything else stays at 0, so SINKING FUND etc. never pollute Share Capital.
                ContribShare? cs = null;
                if (!string.IsNullOrEmpty(c.TransactionNo))
                {
                    contribSharesByTxnNo.TryGetValue(c.TransactionNo, out cs);
                }

                decimal sCapital = 0, sDeposits = 0, sRegFees = 0,
                        sDonor = 0, sLoan = 0, sPassBook = 0;

                switch (summary.Category)
                {
                    case "SHARE_CAPITAL":
                        sCapital = amount;
                        break;

                    case "DEPOSIT":
                        sDeposits = amount;
                        break;

                    case "REGISTRATION_FEE":
                        sRegFees = amount;
                        break;

                    case "DONOR":
                        sDonor = amount;
                        break;

                    case "LOAN_REPAYMENT":
                        sLoan = amount;
                        break;

                    case "PASSBOOK":
                        sPassBook = amount;
                        break;

                    default:
                        // UNKNOWN — do NOT fill any of the 6 money columns.
                        // The total will appear in the generic "Amount" column instead.
                        break;
                }

                // ---------- roll up totals ----------
                summary.ShareCapital += sCapital;
                summary.Deposits += sDeposits;
                summary.RegFees += sRegFees;
                summary.Donations += sDonor;
                summary.LoanAllocations += sLoan;
                summary.PassBook += sPassBook;
                summary.TotalShares += amount;
                summary.TotalAmount += amount;   // <-- generic column for the summary

                // ---------- one transaction row per Contrib ----------
                summary.Transactions.Add(new ShareTransactionDetailDTO
                {
                    TransactionDate = c.ContrDate ?? DateTime.Now,
                    TransactionType = string.IsNullOrWhiteSpace(c.Remarks) ? "Contribution" : c.Remarks!.Trim(),
                    Amount = amount,
                    ShareCapital = sCapital,
                    Deposits = sDeposits,
                    RegFees = sRegFees,
                    Donations = sDonor,
                    LoanAllocations = sLoan,
                    PassBook = sPassBook,
                    ReceiptNo = c.ReceiptNo,
                    TransactionNo = c.TransactionNo,
                    Remarks = c.Remarks,
                    BlockchainTxId = c.BlockchainTxId
                });
            }

            // ============================================================
            // STEP 6: Locked shares for guarantees
            // ============================================================
            var lockedShares = await _context.Loanguar
                .Where(lg => lg.MemberNo == memberNo && lg.CompanyCode == companyCode)
                .SumAsync(lg => lg.Balance ?? 0);

            // ============================================================
            // STEP 7: Order summaries by Sharetypes.Priority
            // ============================================================
            var summaries = shareTypeSummaries.Values
                .OrderBy(s => s.Priority)
                .ThenBy(s => s.SharesCode)
                .ToList();

            // ============================================================
            // STEP 8: Build response
            // ============================================================
            var response = new ShareInquiryResponseDTO
            {
                MemberNo = member.MemberNo,
                MemberName = $"{member.Surname} {member.OtherNames}".Trim(),
                MemberIdNo = member.Idno,
                TotalShareBalance = summaries.Sum(s => s.TotalShares),
                TotalShareCapital = summaries.Sum(s => s.ShareCapital),
                TotalDeposits = summaries.Sum(s => s.Deposits),
                TotalRegFees = summaries.Sum(s => s.RegFees),
                TotalDonations = summaries.Sum(s => s.Donations),
                TotalLoanAllocations = summaries.Sum(s => s.LoanAllocations),
                TotalPassBook = summaries.Sum(s => s.PassBook),
                LockedForGuarantees = lockedShares,
                AvailableShares = summaries.Sum(s => s.TotalShares) - lockedShares,
                ShareTypeSummaries = summaries,
                InquiryTimestamp = DateTime.Now,
                InquiredBy = userId
            };

            return response;
        }

        /// <summary>
        /// Classifies a share type into one of the known contribution categories
        /// based on the share type name and its boolean flags.
        /// Mirrors the logic used in ContributionService.DetermineContributionType.
        /// </summary>
        private string DetermineContributionType(Sharetype shareType, ContributionDTO contributionDto)
        {
            // Get the ShareType name (THIS IS THE ONLY THING WE CHECK)
            var shareTypeName = (shareType.SharesType ?? shareType.SharesCode ?? "").Trim().ToLower();

            // ============================================================
            // 1. SHARE CAPITAL
            // ============================================================
            string[] shareCapitalKeywords = {
        "share capital", "share", "shares", "capital",
        "main shares", "equity", "core shares", "compulsory shares",
        "membership shares"
    };

            foreach (var keyword in shareCapitalKeywords)
            {
                if (shareTypeName.Contains(keyword))
                {
                    return "SHARE_CAPITAL";
                }
            }

            // ============================================================
            // 2. DEPOSIT / SAVINGS
            // ============================================================
            string[] depositKeywords = {
        "deposit", "savings", "saving", "deposits", "share deposit",
        "voluntary", "welfare", "emergency", "flexible"
    };

            foreach (var keyword in depositKeywords)
            {
                if (shareTypeName.Contains(keyword))
                {
                    return "DEPOSIT";
                }
            }

            // ============================================================
            // 3. PASSBOOK
            // ============================================================
            string[] passbookKeywords = {
        "passbook", "pass book", "ledger", "pass_book"
    };

            foreach (var keyword in passbookKeywords)
            {
                if (shareTypeName.Contains(keyword))
                {
                    return "PASSBOOK";
                }
            }

            // ============================================================
            // 4. REGISTRATION FEE
            // ============================================================
            string[] regFeeKeywords = {
        "registration fee", "reg fee", "reg fees", "registration", "entry fee",
        "joining fee", "admin fee", "processing fee", "membership fee",
        "initiation fee", "signup fee", "reg_fee", "regfee"
    };

            foreach (var keyword in regFeeKeywords)
            {
                if (shareTypeName.Contains(keyword))
                {
                    return "REGISTRATION_FEE";
                }
            }

            // ============================================================
            // 5. DONOR
            // ============================================================
            string[] donorKeywords = {
        "donor", "donation", "gift", "grant", "sponsor", "endowment", "charity"
    };

            foreach (var keyword in donorKeywords)
            {
                if (shareTypeName.Contains(keyword))
                {
                    return "DONOR";
                }
            }

            // ============================================================
            // 6. LOAN REPAYMENT
            // ============================================================
            string[] loanKeywords = {
        "loan repayment", "loan", "repayment", "installment", "emi", "loan recovery"
    };

            foreach (var keyword in loanKeywords)
            {
                if (shareTypeName.Contains(keyword))
                {
                    return "LOAN_REPAYMENT";
                }
            }

            // ============================================================
            // 7. BOOLEAN FLAG FALLBACKS
            // ============================================================

            // Name has "fee" but didn't match the reg fee list above
            if (shareTypeName.Contains("fee"))
            {
                return "REGISTRATION_FEE";
            }

            // Share capital flags
            if (shareType.IsMainShares == true || shareType.Issharecapital == true)
            {
                return "SHARE_CAPITAL";
            }

            // Withdrawable + used for guarantee/offset → deposit-like
            if (shareType.Withdrawable == true
                && (shareType.UsedToGuarantee == true || shareType.UsedToOffset == true))
            {
                return "DEPOSIT";
            }

            // ============================================================
            // 8. UNKNOWN — SINKING FUND, DEVELOPMENT FUNDS, WELFARE, etc.
            // ============================================================
            return "UNKNOWN";
        }

        public async Task<LoanInquiryResponseDTO> GetLoanInquiryAsync(string memberNo, string companyCode, string userId)
        {
            var member = await _context.Members
                .FirstOrDefaultAsync(m => m.MemberNo == memberNo && m.CompanyCode == companyCode);

            if (member == null)
            {
                throw new Exception($"Member {memberNo} not found");
            }

            // Get all loans for member
            var loans = await _context.Loans
                .Where(l => l.MemberNo == memberNo && l.CompanyCode == companyCode)
                .OrderByDescending(l => l.ApplicDate)
                .ToListAsync();

            var loanDetails = new List<LoanDetailDTO>();

            foreach (var loan in loans)
            {
                var loanBal = await _context.Loanbal
                    .FirstOrDefaultAsync(lb => lb.LoanNo == loan.LoanNo && lb.Companycode == companyCode);

                var guarantors = await _context.Loanguar
                    .Where(lg => lg.LoanNo == loan.LoanNo && lg.CompanyCode == companyCode)
                    .ToListAsync();

                var repayments = await _context.Repay
                    .Where(r => r.LoanNo == loan.LoanNo && r.CompanyCode == companyCode)
                    .OrderByDescending(r => r.DateReceived)
                    .Take(10)
                    .ToListAsync();

                // Get loan type details
                var loanType = await _context.Loantypes
                    .FirstOrDefaultAsync(lt => lt.LoanCode == loan.LoanCode && lt.CompanyCode == companyCode);

                loanDetails.Add(new LoanDetailDTO
                {
                    LoanNo = loan.LoanNo,
                    LoanCode = loan.LoanCode,
                    LoanType = loanType?.LoanType1 ?? "Unknown",
                    PrincipalAmount = loan.LoanAmt ?? 0,
                    ApprovedAmount = loan.Aamount ?? 0,
                    ApplicationDate = loan.ApplicDate,
                    DisbursementDate = loan.TransactionNo != null ? loan.AuditDateTime : null,
                    InterestRate = loan.Interest ?? 0,
                    RepaymentPeriod = loan.RepayPeriod ?? 0,
                    RepaymentMethod = loan.RepayMethod ?? "Monthly",
                    Purpose = loan.Purpose,
                    Status = GetLoanStatusString(loan.Status),
                    OutstandingBalance = loanBal?.Balance ?? 0,
                    OutstandingInterest = (loanBal?.IntrOwed ?? 0) + (loanBal?.Penalty ?? 0),
                    TotalRepaid = repayments.Sum(r => r.Amount ?? 0),
                    LastPaymentDate = repayments.FirstOrDefault()?.DateReceived,
                    NextDueDate = loanBal?.Nextduedate,
                    IsOverdue = loanBal?.Nextduedate < DateTime.Now && (loanBal?.Balance ?? 0) > 0,
                    Guarantors = guarantors.Select(g => new GuarantorInfoDTO
                    {
                        MemberNo = g.MemberNo,
                        FullName = g.FullNames,
                        GuaranteeAmount = g.Amount ?? 0,
                        Balance = g.Balance ?? 0
                    }).ToList(),
                    RecentRepayments = repayments.Select(r => new RepaymentInfoDTO
                    {
                        PaymentDate = r.DateReceived ?? DateTime.Now,
                        Amount = r.Amount ?? 0,
                        Principal = r.Principal ?? 0,
                        Interest = r.Interest ?? 0,
                        Penalty = r.Penalty ?? 0,
                        ReceiptNo = r.ReceiptNo,
                        BalanceAfter = r.LoanBalance ?? 0
                    }).ToList()
                });
            }

            // Calculate loan statistics
            var activeLoans = loanDetails.Where(l => l.Status == "Active" || l.Status == "Disbursed").ToList();
            var overdueLoans = loanDetails.Where(l => l.IsOverdue).ToList();
            var completedLoans = loanDetails.Where(l => l.Status == "Closed").ToList();

            var response = new LoanInquiryResponseDTO
            {
                MemberNo = member.MemberNo,
                MemberName = $"{member.Surname} {member.OtherNames}",
                TotalLoans = loanDetails.Count,
                TotalBorrowed = loanDetails.Sum(l => l.DisbursedAmount > 0 ? l.DisbursedAmount : l.PrincipalAmount),
                TotalOutstanding = loanDetails.Sum(l => l.OutstandingBalance + l.OutstandingInterest),
                TotalRepaid = loanDetails.Sum(l => l.TotalRepaid),
                ActiveLoansCount = activeLoans.Count,
                OverdueLoansCount = overdueLoans.Count,
                CompletedLoansCount = completedLoans.Count,
                Loans = loanDetails,
                InquiryTimestamp = DateTime.Now,
                InquiredBy = userId
            };

            return response;
        }

        public async Task<TransactionInquiryResponseDTO> GetTransactionInquiryAsync(
    string memberNo, string companyCode, string userId)
        {
            var member = await _context.Members
                .FirstOrDefaultAsync(m => m.MemberNo == memberNo && m.CompanyCode == companyCode);

            if (member == null)
                throw new Exception($"Member {memberNo} not found");

            // ============================================================
            // 1. Contributions (one row per Contribs row, no Dregard filter)
            // ============================================================
            var contribRows = await (
                from c in _context.Contribs
                where c.MemberNo == memberNo && c.CompanyCode == companyCode
                join st in _context.Sharetypes
                    on new { Sharescode = c.Sharescode!, CompanyCode = c.CompanyCode! }
                    equals new { Sharescode = st.SharesCode, CompanyCode = st.CompanyCode! }
                    into stJoin
                from st in stJoin.DefaultIfEmpty()
                select new
                {
                    c.Id,
                    c.TransactionNo,
                    c.ReceiptNo,
                    c.Sharescode,
                    SharesType = st != null ? st.SharesType : null,
                    c.Amount,
                    c.ShareBal,
                    c.ContrDate,
                    c.AuditTime,
                    c.TransBy,
                    c.Dregard
                }
            ).AsNoTracking().ToListAsync();

            // ============================================================
            // 2. Repayments (all rows; LoanBalance is now corrected in DB)
            // ============================================================
            var repayRows = await _context.Repay
                .Where(r => r.MemberNo == memberNo && r.CompanyCode == companyCode)
                .Select(r => new
                {
                    r.Id,
                    r.ReceiptNo,
                    r.Amount,
                    r.LoanBalance,
                    r.DateReceived,
                    r.Transby,
                    r.LoanNo
                })
                .AsNoTracking()
                .ToListAsync();

            // ============================================================
            // 3. Build a unified row list. We carry Source and SourceNo
            //    (TransactionNo for contribs, NULL for repay) so the final
            //    sort matches the SQL exactly:
            //      ORDER BY TransDate DESC, Source, TransactionNo, Sharescode
            // ============================================================
            var rows = new List<TransRow>(contribRows.Count + repayRows.Count);

            foreach (var c in contribRows)
            {
                rows.Add(new TransRow
                {
                    Source = "CONTRIB",
                    SourceId = c.Id,
                    TransactionNo = c.TransactionNo,
                    Sharescode = c.Sharescode,
                    TransDate = c.ContrDate ?? c.AuditTime,
                    ReceiptNo = c.ReceiptNo,
                    Amount = c.Amount ?? 0m,
                    BalanceAfter = c.ShareBal ?? 0m,
                    ProcessedBy = c.TransBy,
                    Description = c.SharesType ?? c.Sharescode ?? "Shares",
                    IsContribution = true
                });
            }

            foreach (var r in repayRows)
            {
                rows.Add(new TransRow
                {
                    Source = "REPAY",
                    SourceId = r.Id,
                    TransactionNo = null,
                    Sharescode = null,
                    TransDate = r.DateReceived ?? DateTime.Now,
                    ReceiptNo = r.ReceiptNo,
                    Amount = r.Amount ?? 0m,
                    BalanceAfter = r.LoanBalance ?? 0m,
                    ProcessedBy = r.Transby,
                    Description = $"Loan Repayment - {r.LoanNo}",
                    IsContribution = false
                });
            }

            // ============================================================
            // 4. Sort EXACTLY like the SQL:
            //    ORDER BY TransDate DESC, Source, TransactionNo, Sharescode
            // ============================================================
            rows = rows
                .OrderByDescending(x => x.TransDate)
                .ThenBy(x => x.Source)                       // "CONTRIB" < "REPAY"
                .ThenBy(x => x.TransactionNo ?? string.Empty)
                .ThenBy(x => x.Sharescode ?? string.Empty)
                .ToList();

            // ============================================================
            // 5. Project to TransactionDetailDTO
            // ============================================================
            var transactions = new List<TransactionDetailDTO>(rows.Count);

            foreach (var x in rows)
            {
                transactions.Add(new TransactionDetailDTO
                {
                    TransactionDate = x.TransDate,
                    TransactionType = x.IsContribution ? "Share Purchase" : "Loan Repayment",
                    Description = x.Description,
                    Debit = x.Amount,
                    Credit = 0,
                    Balance = x.BalanceAfter,
                    Reference = x.ReceiptNo,
                    BlockchainTxId = null,
                    ProcessedBy = x.ProcessedBy
                });
            }

            // ============================================================
            // 6. Totals
            //    TotalDeposits       = sum of contribution amounts
            //    TotalWithdrawals    = sum of repayments (money leaving the
            //                          member's cash flow to service the loan)
            //    NetPosition         = deposits − withdrawals
            //    (Adjust here if your business treats these differently.)
            // ============================================================
            decimal totalDeposits = rows.Where(x => x.IsContribution).Sum(x => x.Amount);
            decimal totalWithdrawals = rows.Where(x => !x.IsContribution).Sum(x => x.Amount);
            decimal totalAmountPaidToLoan = totalWithdrawals;   // alias for clarity

            return new TransactionInquiryResponseDTO
            {
                MemberNo = member.MemberNo,
                MemberName = $"{member.Surname} {member.OtherNames}".Trim(),
                TotalTransactions = transactions.Count,
                TotalDeposits = totalDeposits,
                TotalWithdrawals = totalWithdrawals,
                NetPosition = totalDeposits - totalWithdrawals,
                Transactions = transactions,
                InquiryTimestamp = DateTime.Now,
                InquiredBy = userId
            };
        }

        // ================================================================
        // Private helper type — keeps the SQL shape until the last step
        // ================================================================
        private sealed class TransRow
        {
            public string Source { get; set; } = "";          // "CONTRIB" | "REPAY"
            public int SourceId { get; set; }
            public string? TransactionNo { get; set; }         // Contrib only
            public string? Sharescode { get; set; }            // Contrib only
            public DateTime TransDate { get; set; }
            public string? ReceiptNo { get; set; }
            public decimal Amount { get; set; }
            public decimal BalanceAfter { get; set; }
            public string? ProcessedBy { get; set; }
            public string Description { get; set; } = "";
            public bool IsContribution { get; set; }
        }

        public async Task<MemberSearchResponseDTO> SearchMembersAsync(MemberSearchDTO searchDto, string companyCode, string userId)
        {
            var query = _context.Members
                .Where(m => m.CompanyCode == companyCode);

            // Apply search filters
            if (!string.IsNullOrEmpty(searchDto.MemberNo))
            {
                query = query.Where(m => m.MemberNo.Contains(searchDto.MemberNo));
            }

            if (!string.IsNullOrEmpty(searchDto.FullName))
            {
                query = query.Where(m => (m.Surname + " " + m.OtherNames).Contains(searchDto.FullName));
            }

            if (!string.IsNullOrEmpty(searchDto.IdNo))
            {
                query = query.Where(m => m.Idno == searchDto.IdNo);
            }

            if (!string.IsNullOrEmpty(searchDto.PhoneNo))
            {
                query = query.Where(m => m.PhoneNo == searchDto.PhoneNo || m.MobileNo == searchDto.PhoneNo);
            }

            if (!string.IsNullOrEmpty(searchDto.Email))
            {
                query = query.Where(m => m.Email == searchDto.Email || m.EmailAddress == searchDto.Email);
            }

            if (!string.IsNullOrEmpty(searchDto.Department))
            {
                query = query.Where(m => m.Dept == searchDto.Department);
            }

            if (!string.IsNullOrEmpty(searchDto.Station))
            {
                query = query.Where(m => m.Station == searchDto.Station);
            }

            if (searchDto.Status.HasValue)
            {
                query = query.Where(m => m.Status == searchDto.Status.Value);
            }

            if (searchDto.FromDate.HasValue)
            {
                query = query.Where(m => m.ApplicDate >= searchDto.FromDate.Value);
            }

            if (searchDto.ToDate.HasValue)
            {
                query = query.Where(m => m.ApplicDate <= searchDto.ToDate.Value);
            }

            var totalCount = await query.CountAsync();

            var members = await query
                .OrderBy(m => m.MemberNo)
                .Skip((searchDto.Page - 1) * searchDto.PageSize)
                .Take(searchDto.PageSize)
                .Select(m => new MemberSearchResultDTO
                {
                    MemberNo = m.MemberNo,
                    FullName = m.Surname + " " + m.OtherNames,
                    IdNo = m.Idno,
                    PhoneNo = m.PhoneNo ?? m.MobileNo,
                    Email = m.Email ?? m.EmailAddress,
                    Department = m.Dept,
                    Station = m.Station,
                    Status = m.Status == 1 ? "Active" : "Inactive",
                    DateJoined = m.ApplicDate ?? DateTime.Now,
                    ShareBalance = m.ShareCap ?? 0
                })
                .ToListAsync();

            var response = new MemberSearchResponseDTO
            {
                SearchCriteria = searchDto,
                TotalCount = totalCount,
                Page = searchDto.Page,
                PageSize = searchDto.PageSize,
                TotalPages = (int)Math.Ceiling((double)totalCount / searchDto.PageSize),
                Members = members,
                InquiryTimestamp = DateTime.Now,
                InquiredBy = userId
            };

            return response;
        }

        /// <summary>
        /// Gets the complete repayment history for a specific loan with accurate balance tracking.
        /// </summary>
        /// <param name="memberNo">The member number</param>
        /// <param name="loanNo">The loan number</param>
        /// <param name="companyCode">The company code</param>
        /// <param name="userId">The user ID performing the inquiry</param>
        /// <returns>LoanRepaymentHistoryDTO with full repayment details</returns>
        public async Task<LoanRepaymentHistoryDTO> GetLoanRepaymentHistoryAsync(
            string memberNo, string loanNo, string companyCode, string userId)
        {
            // ============================================================
            // STEP 1: Load loan / member / loantype / loanbal / company
            // ============================================================
            var loan = await _context.Loans
                .FirstOrDefaultAsync(l => l.LoanNo == loanNo
                                       && l.MemberNo == memberNo
                                       && l.CompanyCode == companyCode);

            if (loan == null)
                throw new Exception($"Loan {loanNo} not found for member {memberNo}");

            var member = await _context.Members
                .FirstOrDefaultAsync(m => m.MemberNo == memberNo && m.CompanyCode == companyCode);

            var loanType = await _context.Loantypes
                .FirstOrDefaultAsync(lt => lt.LoanCode == loan.LoanCode && lt.CompanyCode == companyCode);

            var loanBal = await _context.Loanbal
                .FirstOrDefaultAsync(lb => lb.LoanNo == loanNo && lb.Companycode == companyCode);

            var company = await _context.Companies
                .FirstOrDefaultAsync(c => c.CompanyCode == companyCode);

            // ============================================================
            // STEP 2: Pull ALL repayments (no TOP 10) — oldest first for
            //         running-balance math; we reverse for display later.
            // ============================================================
            var repayEntities = await _context.Repay
                .Where(r => r.LoanNo == loanNo && r.CompanyCode == companyCode)
                .OrderBy(r => r.DateReceived)
                .ThenBy(r => r.Id)
                .ToListAsync();

            // ============================================================
            // STEP 3: Normalise repayments oldest → newest so BalanceBefore
            //         is accurate. We trust Repay.Amount (your stored
            //         Principal/Interest are inconsistent:
            //         5000.01 + 100 != 5150).
            //
            //         Allocation: penalty → interest → principal.
            //         For the FINAL payment, principal = remaining balance,
            //         interest = Amount − principal − penalty.
            // ============================================================
            decimal approvedPrincipal = loan.Aamount.HasValue && loan.Aamount.Value > 0
                ? loan.Aamount.Value
                : (loan.LoanAmt ?? 0);

            decimal balanceBefore = approvedPrincipal;
            var normalised = new List<RepaymentHistoryDetailDTO>(repayEntities.Count);

            int paymentNumber = 1;
            foreach (var r in repayEntities)
            {
                decimal amountPaid = r.Amount ?? 0;
                decimal storedPenalty = r.Penalty ?? 0;
                decimal storedInterest = r.Interest ?? 0;

                // ---- allocate penalty first ----
                decimal penaltyPortion = Math.Min(storedPenalty, amountPaid);
                decimal remaining = amountPaid - penaltyPortion;

                // ---- then interest, then principal ----
                decimal principalPortion, interestPortion;

                if (remaining >= balanceBefore)
                {
                    // Payment clears (or exceeds) the principal → principal = balanceBefore,
                    // the rest is interest. This is exactly your LOAN01… case:
                    //   5000 principal + (5150 − 5000) = 150 interest.
                    principalPortion = balanceBefore;
                    interestPortion = remaining - principalPortion;
                }
                else
                {
                    // Partial payment: use stored interest if it's ≤ remaining,
                    // otherwise allocate all remaining to principal.
                    interestPortion = storedInterest > 0 && storedInterest <= remaining
                        ? storedInterest
                        : 0m;
                    principalPortion = remaining - interestPortion;
                }

                decimal balanceAfter = Math.Max(0m, balanceBefore - principalPortion);

                // --------------------------------------------------------
                // Derive status (Repay has no Status column — avoids CS1061)
                // --------------------------------------------------------
                string derivedStatus;
                if (balanceAfter <= 0.01m)
                    derivedStatus = "Full Settlement";
                else if (r.DateReceived.HasValue
                         && loanBal?.Nextduedate != null
                         && r.DateReceived.Value > loanBal.Nextduedate.Value)
                    derivedStatus = "Overdue";
                else
                    derivedStatus = "On-time";

                normalised.Add(new RepaymentHistoryDetailDTO
                {
                    Id = r.Id,
                    PaymentNumber = paymentNumber++,
                    PaymentDate = r.DateReceived ?? DateTime.Now,
                    ReceiptNo = r.ReceiptNo ?? string.Empty,
                    ReferenceNo = r.ReceiptNo,
                    Remarks = r.Remarks,
                    AmountPaid = amountPaid,
                    PrincipalPaid = principalPortion,
                    InterestPaid = interestPortion,
                    PenaltyPaid = penaltyPortion,
                    BalanceBefore = balanceBefore,
                    BalanceAfter = balanceAfter,
                    Status = derivedStatus,
                    ProcessedBy = r.AuditId,
                    BlockchainTxId = r.BlockchainTxId
                });

                balanceBefore = balanceAfter;
            }

            // Newest first for display
            normalised = normalised
                .OrderByDescending(x => x.PaymentDate)
                .ThenByDescending(x => x.Id)
                .ToList();

            // ============================================================
            // STEP 4: Totals derived from normalised rows
            // ============================================================
            decimal totalAmountPaid = normalised.Sum(x => x.AmountPaid);
            decimal totalPrincipalPaid = normalised.Sum(x => x.PrincipalPaid);
            decimal totalInterestPaid = normalised.Sum(x => x.InterestPaid);
            decimal totalPenaltyPaid = normalised.Sum(x => x.PenaltyPaid);

            // ============================================================
            // STEP 5: Outstanding — prefer Loanbal, else derive
            // ============================================================
            decimal outstandingPrincipal = loanBal?.Balance
                ?? Math.Max(0m, approvedPrincipal - totalPrincipalPaid);
            decimal outstandingInterest = loanBal?.IntrOwed ?? 0m;
            decimal outstandingPenalty = loanBal?.Penalty ?? 0m;
            decimal totalOutstanding = outstandingPrincipal + outstandingInterest + outstandingPenalty;

            // ============================================================
            // STEP 6: Original total & % paid
            //   Original = principal + total interest charged over life
            //            = 5000 + (150 + 0) = 5150 for your case.
            // ============================================================
            decimal originalPrincipal = approvedPrincipal;
            decimal totalInterestCharged = totalInterestPaid + outstandingInterest;

            // Fallback: if no interest ever charged but loan has rate+period,
            // estimate simple interest over the loan's tenure.
            if (totalInterestCharged == 0m
                && loan.Interest is > 0
                && loan.RepayPeriod is > 0)
            {
                totalInterestCharged = Math.Round(
                    originalPrincipal * (loan.Interest.Value / 100m) * (loan.RepayPeriod.Value / 12m),
                    2);
            }

            decimal originalTotalAmount = originalPrincipal
                                        + totalInterestCharged
                                        + totalPenaltyPaid
                                        + outstandingPenalty;

            decimal percentagePaid = originalTotalAmount > 0m
                ? Math.Min(100m, (totalAmountPaid / originalTotalAmount) * 100m)
                : (totalOutstanding <= 0.01m ? 100m : 0m);

            bool isFullyPaid = totalOutstanding <= 0.01m;

            // ============================================================
            // STEP 7: Build DTO — every non-nullable string gets a fallback
            // ============================================================
            return new LoanRepaymentHistoryDTO
            {
                // Company (non-nullable)
                CompanyName = company?.CompanyName ?? "SACCO",
                CompanyAddress = BuildCompanyAddress(company),
                CompanyPhone = company?.Telephone ?? "",
                CompanyEmail = company?.Email ?? "",

                // Member (non-nullable strings → fallback)
                MemberNo = member?.MemberNo ?? memberNo,
                MemberName = member != null
                    ? $"{member.Surname} {member.OtherNames}".Trim()
                    : memberNo,
                MemberIdNo = member?.Idno ?? "",
                MemberPhone = member?.PhoneNo ?? member?.MobileNo ?? "",
                MemberEmail = member?.Email ?? member?.EmailAddress ?? "",

                // Loan
                LoanNo = loan.LoanNo,
                LoanCode = loan.LoanCode ?? "",
                LoanType = loanType?.LoanType1 ?? loan.LoanCode ?? "Unknown",
                LoanStatus = GetLoanStatusString(loan.Status),
                PrincipalAmount = originalPrincipal,
                ApprovedAmount = loan.Aamount ?? 0m,
                InterestRate = loan.Interest ?? 0m,
                RepaymentPeriod = loan.RepayPeriod ?? 0,
                RepaymentMethod = loan.RepayMethod ?? "N/A",
                ApplicationDate = loan.ApplicDate,
                DisbursementDate = loan.TransactionNo != null ? loan.AuditDateTime : null,

                // Totals
                TotalAmountPaid = totalAmountPaid,
                TotalPrincipalPaid = totalPrincipalPaid,
                TotalInterestPaid = totalInterestPaid,
                TotalPenaltyPaid = totalPenaltyPaid,
                OriginalTotalAmount = originalTotalAmount,
                PercentagePaid = percentagePaid,

                // Outstanding
                OutstandingPrincipal = outstandingPrincipal,
                OutstandingInterest = outstandingInterest,
                OutstandingPenalty = outstandingPenalty,
                TotalOutstanding = totalOutstanding,

                // Flags
                IsFullyPaid = isFullyPaid,
                IsOverdue = (loanBal?.Nextduedate != null
                             && loanBal.Nextduedate < DateTime.Now
                             && outstandingPrincipal > 0),

                // Audit
                BlockchainTxId = loan.BlockchainTxId,
                InquiryTimestamp = DateTime.Now,
                InquiredBy = userId ?? "Unknown",

                Repayments = normalised
            };
        }

        // ================================================================
        // Helper: build a non-null company address string
        // ================================================================
        private static string BuildCompanyAddress(Company? company)
        {
            if (company == null) return "";
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(company.Address)) parts.Add(company.Address);
            if (!string.IsNullOrWhiteSpace(company.County)) parts.Add(company.County);
            return string.Join(", ", parts);
        }

        private string GetLoanStatusString(int? status)
        {
            return status switch
            {
                1 => "Draft",
                2 => "Submitted",
                3 => "Under Appraisal",
                4 => "Approved",
                5 => "Endorsed",
                6 => "Disbursed",
                7 => "Closed",
                8 => "Defaulted",
                9 => "Written Off",
                10 => "Rejected",
                _ => "Unknown"
            };
        }
    }
}
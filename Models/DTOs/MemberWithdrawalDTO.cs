// Models/DTOs/WithdrawalDTOs.cs
using System;
using System.ComponentModel.DataAnnotations;

namespace SACCOBlockChainSystem.Models.DTOs
{
    public class MemberWithdrawalDTO
    {
        [Required]
        [Display(Name = "Withdrawal Type")]
        public string WithdrawalType { get; set; } = null!;

        [Required]
        [DataType(DataType.Date)]
        [Display(Name = "Withdrawal Date")]
        public DateTime WithdrawalDate { get; set; } = DateTime.Now;

        [Display(Name = "Payment Method")]
        public string? PaymentMethod { get; set; }

        [Display(Name = "Bank Name")]
        public string? BankName { get; set; }

        [Display(Name = "Bank Account Number")]
        public string? BankAccountNo { get; set; }

        [Display(Name = "Account Name")]
        public string? AccountName { get; set; }

        [Display(Name = "Cheque Number")]
        public string? ChequeNo { get; set; }

        [Phone]
        [Display(Name = "Mobile Number")]
        public string? MobileNo { get; set; }

        [Display(Name = "Remarks")]
        public string? Remarks { get; set; }

        [Display(Name = "Document Path")]
        public string? DocumentPath { get; set; }
        public DateTime WithdrawalNoticeDate { get; internal set; }
    }
    public class WithdrawalCalculationDTO
    {
        public decimal TotalSharesValue { get; set; }
        public decimal TotalDeposits { get; set; }
        public decimal OutstandingLoans { get; set; }
        public decimal PenaltiesAndDeductions { get; set; }
        public decimal NetPayableAmount { get; set; }
        public bool HasOutstandingLoans { get; set; }
        public bool IsEligibleForWithdrawal { get; set; }
        public string? EligibilityMessage { get; set; }
    }

    public class WithdrawalResponseDTO
    {
        public int Id { get; set; }
        public string WithdrawalNo { get; set; } = null!;
        public string MemberNo { get; set; } = null!;
        public string MemberName { get; set; } = null!;
        public DateTime WithdrawalDate { get; set; }
        public string WithdrawalType { get; set; } = null!;
        public string Status { get; set; } = null!;
        public decimal TotalSharesValue { get; set; }
        public decimal OutstandingLoans { get; set; }
        public decimal NetPayableAmount { get; set; }
        public string? PaymentMethod { get; set; }
        public DateTime? PaymentDate { get; set; }
        public string? ApprovedBy { get; set; }
        public DateTime? ApprovalDate { get; set; }
        public string? BlockchainTxId { get; set; }
        public DateTime CreatedAt { get; set; }
        public bool Success { get; set; }
        public string Message { get; set; } = string.Empty;
        public int ContribId { get; set; }
        public string ReceiptNo { get; set; } = string.Empty;
        public string TransactionNo { get; set; } = string.Empty;
        public decimal AmountWithdrawn { get; set; }
        public decimal RemainingBalance { get; set; }
        public string? Error { get; set; }
    }
    public class WithdrawableShareTypeDTO
    {
        public string SharesCode { get; set; } = string.Empty;
        public string SharesType { get; set; } = string.Empty;
        public string Category { get; set; } = string.Empty;   // DEPOSIT / PASSBOOK / SHARE_CAPITAL / REGISTRATION_FEE / DONOR / LOAN_REPAYMENT
        public decimal AvailableBalance { get; set; }
        public decimal MinAmount { get; set; }
        public decimal? MaxAmount { get; set; }
        public bool IsMainShares { get; set; }
        public bool IsWithdrawable { get; set; }
        public string? SharesAcc { get; set; }
    }

    public class WithdrawalRequestDTO
    {
        public string MemberNo { get; set; } = string.Empty;
        public string SharesCode { get; set; } = string.Empty;
        public decimal Amount { get; set; }
        public string PaymentMethod { get; set; } = "CASH"; // CASH | BANK TRANSFER | CHEQUE
        public string? ReferenceNo { get; set; }
        public string? Remarks { get; set; }
        public DateTime WithdrawalDate { get; set; } = DateTime.Now;
        public string CompanyCode { get; set; } = string.Empty;
        public string CreatedBy { get; set; } = string.Empty;
    }

    public class ShareWithdrawalItemDTO
    {
        public string SharesCode { get; set; } = "";
        public decimal Amount { get; set; }
        public string? PaymentMethod { get; set; } = "CASH";
        public string? ReferenceNo { get; set; }
        public string? Remarks { get; set; }
        public DateTime WithdrawalDate { get; set; } = DateTime.Now;
    }

    public class BulkShareWithdrawalRequestDTO
    {
        public string MemberNo { get; set; } = "";
        public string CompanyCode { get; set; } = "";
        public string CreatedBy { get; set; } = "";
        public List<ShareWithdrawalItemDTO> Withdrawals { get; set; } = new();
    }

    public class BulkShareWithdrawalResponseDTO
    {
        public bool Success { get; set; }
        public string Message { get; set; } = "";
        public List<ShareWithdrawalResultItemDTO> Items { get; set; } = new();
        public decimal TotalWithdrawn { get; set; }
    }

    public class ShareWithdrawalResultItemDTO
    {
        public string SharesCode { get; set; } = "";
        public string SharesType { get; set; } = "";
        public decimal Amount { get; set; }
        public string ReceiptNo { get; set; } = "";
        public string TransactionNo { get; set; } = "";
        public string? BlockchainTxId { get; set; }
        public decimal RemainingBalance { get; set; }
    }
}
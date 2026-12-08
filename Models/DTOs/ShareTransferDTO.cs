using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace SACCOBlockChainSystem.Models.DTOs
{
    public class ShareTransferDTO
    {
        public string? TransferNo { get; set; }

        [Required(ErrorMessage = "Transferor is required")]
        [Display(Name = "Transferor Member No")]
        public string TransferorMemberNo { get; set; } = "";

        [Required(ErrorMessage = "Transferee is required")]
        [Display(Name = "Transferee Member No")]
        public string TransfereeMemberNo { get; set; } = "";

        [Required(ErrorMessage = "Share type is required")]
        [Display(Name = "Share Type")]
        public string SharesCode { get; set; } = "";

        [Required]
        [Range(1, double.MaxValue, ErrorMessage = "Number of shares must be greater than 0")]
        [Display(Name = "Number of Shares")]
        public decimal NumberOfShares { get; set; }

        [Required]
        [Range(0.01, double.MaxValue, ErrorMessage = "Price per share must be greater than 0")]
        [Display(Name = "Price per Share")]
        public decimal PricePerShare { get; set; }

        [Required]
        [Display(Name = "Transfer Date")]
        [DataType(DataType.Date)]
        public DateTime TransferDate { get; set; } = DateTime.Now;

        [Display(Name = "Transfer Type")]
        public string TransferType { get; set; } = "Sale";

        // ============================================================
        // MANUAL CHARGES — user types these; nothing hard-coded
        // ============================================================
        [Range(0, double.MaxValue)]
        [Display(Name = "Transfer Fee")]
        public decimal TransferFee { get; set; } = 0;

        [Range(0, double.MaxValue)]
        [Display(Name = "Stamp Duty")]
        public decimal StampDuty { get; set; } = 0;

        [Range(0, double.MaxValue)]
        [Display(Name = "Other Charges")]
        public decimal OtherCharges { get; set; } = 0;

        [Display(Name = "Payment Method")]
        public string? PaymentMethod { get; set; }

        [Display(Name = "Payment Reference")]
        public string? PaymentReference { get; set; }

        [Display(Name = "Remarks")]
        [StringLength(500)]
        public string? Remarks { get; set; }

        [Display(Name = "Transfer Document")]
        [StringLength(500)]
        public string? TransferDocumentPath { get; set; }

        // Computed display-only (not bound from form)
        public decimal TotalAmount => NumberOfShares * PricePerShare;
        public decimal TotalCharges => TransferFee + StampDuty + OtherCharges;
        public decimal NetToTransferor => TotalAmount - TotalCharges;
        public string? ProcessedBy { get; set; }
    }

    public class ShareTransferResponseDTO
    {
        public int Id { get; set; }
        public string TransferNo { get; set; } = "";
        public string TransferorMemberNo { get; set; } = "";
        public string TransferorName { get; set; } = "";
        public string TransfereeMemberNo { get; set; } = "";
        public string TransfereeName { get; set; } = "";
        public string SharesCode { get; set; } = "";
        public string SharesType { get; set; } = "";
        public decimal NumberOfShares { get; set; }
        public decimal PricePerShare { get; set; }
        public decimal TotalAmount { get; set; }
        public decimal TransferFee { get; set; }
        public decimal StampDuty { get; set; }
        public decimal OtherCharges { get; set; }
        public decimal TotalCharges { get; set; }
        public decimal NetToTransferor => TotalAmount - TotalCharges;
        public DateTime TransferDate { get; set; }
        public string TransferType { get; set; } = "";
        public string Status { get; set; } = "";
        public string? ApprovedBy { get; set; }
        public DateTime? ApprovalDate { get; set; }
        public string? BlockchainTxId { get; set; }
        public DateTime CreatedAt { get; set; }
        public string? CreatedBy { get; set; }
    }

    public class ShareTransferApprovalActionDTO
    {
        public int Id { get; set; }
        public string? Comments { get; set; }
        public string? Reason { get; set; }     // for reject / cancel
    }

    //public class ShareTransferDTO
    //{
    //    [Required]
    //    [Display(Name = "Transferor Member Number")]
    //    public string TransferorMemberNo { get; set; } = null!;

    //    [Required]
    //    [Display(Name = "Transferee Member Number")]
    //    public string TransfereeMemberNo { get; set; } = null!;

    //    [Required]
    //    [Display(Name = "Shares Code")]
    //    public string SharesCode { get; set; } = null!;

    //    [Required]
    //    [Range(0.01, double.MaxValue)]
    //    [Display(Name = "Number of Shares")]
    //    public decimal NumberOfShares { get; set; }

    //    [Required]
    //    [Range(0.01, double.MaxValue)]
    //    [Display(Name = "Price Per Share")]
    //    public decimal PricePerShare { get; set; }

    //    [Display(Name = "Transfer Type")]
    //    public string TransferType { get; set; } = "Sale";

    //    [DataType(DataType.Date)]
    //    [Display(Name = "Transfer Date")]
    //    public DateTime TransferDate { get; set; } = DateTime.Now;

    //    [Display(Name = "Payment Method")]
    //    public string? PaymentMethod { get; set; }

    //    [Display(Name = "Payment Reference")]
    //    public string? PaymentReference { get; set; }

    //    [Display(Name = "Transfer Document Path")]
    //    public string? TransferDocumentPath { get; set; }

    //    [Display(Name = "Remarks")]
    //    public string? Remarks { get; set; }
    //    public string? ProcessedBy { get; set; }
    //}

    //public class ShareTransferResponseDTO
    //{
    //    public int Id { get; set; }
    //    public string TransferNo { get; set; } = null!;
    //    public string TransferorMemberNo { get; set; } = null!;
    //    public string TransferorName { get; set; } = null!;
    //    public string TransfereeMemberNo { get; set; } = null!;
    //    public string TransfereeName { get; set; } = null!;
    //    public string SharesCode { get; set; } = null!;
    //    public string SharesType { get; set; } = null!;
    //    public decimal NumberOfShares { get; set; }
    //    public decimal PricePerShare { get; set; }
    //    public decimal TotalAmount { get; set; }
    //    public DateTime TransferDate { get; set; }
    //    public string TransferType { get; set; } = null!;
    //    public string Status { get; set; } = null!;
    //    public decimal TransferFee { get; set; }
    //    public decimal StampDuty { get; set; }
    //    public decimal TotalCharges { get; set; }
    //    public string? ApprovedBy { get; set; }
    //    public DateTime? ApprovalDate { get; set; }
    //    public string? BlockchainTxId { get; set; }
    //    public DateTime CreatedAt { get; set; }
    //}

    public class ShareTransferCalculationDTO
    {
        public decimal TransferorBalanceBefore { get; set; }
        public decimal TransferorBalanceAfter { get; set; }
        public decimal TransfereeBalanceBefore { get; set; }
        public decimal TransfereeBalanceAfter { get; set; }
        public decimal TransferFee { get; set; }
        public decimal StampDuty { get; set; }
        public decimal TotalCharges { get; set; }
        public bool IsTransferorEligible { get; set; }
        public bool IsTransfereeEligible { get; set; }
        public string? EligibilityMessage { get; set; }
        public decimal OtherCharges { get; set; }
        public decimal TotalAmount { get; set; }
    }
}
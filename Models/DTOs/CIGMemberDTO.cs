// Models/DTOs/CIGMemberDTO.cs
using System.ComponentModel.DataAnnotations;

namespace SACCOBlockChainSystem.Models.DTOs
{
    // ============================================================
    // READ / RESPONSE DTO
    // ============================================================
    public class CIGMemberDTO
    {
        public int Id { get; set; }

        [Required(ErrorMessage = "MemberNo is required")]
        [StringLength(100)]
        [Display(Name = "MemberNo")]
        public string MemberNo { get; set; } = null!;

        [Required(ErrorMessage = "Surname is required")]
        [StringLength(100)]
        [Display(Name = "Surname")]
        public string Sunname { get; set; } = null!;

        [Required(ErrorMessage = "Other Names are required")]
        [StringLength(100)]
        [Display(Name = "Other Names")]
        public string Othername { get; set; } = null!;

        [Required(ErrorMessage = "ID Number is required")]
        [StringLength(50)]
        [Display(Name = "ID Number")]
        public string IdNo { get; set; } = null!;

        [Display(Name = "Date of Birth")]
        [DataType(DataType.Date)]
        public string? DOB { get; set; }

        [Display(Name = "Gender")]
        [StringLength(20)]
        public string? Gender { get; set; }

        [Display(Name = "Corporate Code")]
        [StringLength(50)]
        public string? Coopratecode { get; set; }

        [Display(Name = "Company Code")]
        [StringLength(50)]
        public string? Companycode { get; set; }

        [Display(Name = "Created By")]
        [StringLength(100)]
        public string? AuditId { get; set; }

        [Display(Name = "Created At")]
        public DateTime? Audittime { get; set; }

        [Display(Name = "Blockchain Transaction ID")]
        [StringLength(255)]
        public string? BlockchainTxId { get; set; }
    }

    // ============================================================
    // SAVE / BULK REQUEST
    // ============================================================
    public class SaveCIGMembersRequest
    {
        public string CompanyCode { get; set; } = null!;

        /// <summary>
        /// Primary member whose CIG members are being saved.
        /// Required — each CIG member row is linked to this member.
        /// </summary>
        [Required(ErrorMessage = "Primary MemberNo is required")]
        public string MemberNo { get; set; } = null!;

        /// <summary>
        /// Optional — CIG group code. If null, the company's Individual CIG is used.
        /// </summary>
        public string? CigCode { get; set; }

        public List<CIGMemberRow> Rows { get; set; } = new();
    }

    // ============================================================
    // ROW DTO (one CIG member in the save request)
    // ============================================================
    public class CIGMemberRow
    {
        public int? Id { get; set; }
        public string? MemberNo { get; set; }

        [Required(ErrorMessage = "Surname is required")]
        [StringLength(100)]
        public string Sunname { get; set; } = null!;

        [Required(ErrorMessage = "Other Names are required")]
        [StringLength(100)]
        public string Othername { get; set; } = null!;

        [Required(ErrorMessage = "ID Number is required")]
        [StringLength(50)]
        public string IdNo { get; set; } = null!;

        [StringLength(50)]
        public string? DOB { get; set; }

        [StringLength(20)]
        public string? Gender { get; set; }

        [StringLength(50)]
        public string? Coopratecode { get; set; }
    }
}
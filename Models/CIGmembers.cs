using System.ComponentModel.DataAnnotations;

namespace SACCOBlockChainSystem.Models
{
    public class CIGmembers
    {
        public int Id { get; set; }
        public string? MemberNo { get; set; } //memberno from members table
        public string? sunname { get; set; }
        public string? Othername { get; set; }
        public string? IdNo { get; set; }
        public string? DOB { get; set; }
        public string? Gender { get; set; }
        public string? Coopratecode { get; set; } //memberno from members table  
        public string? companycode { get; set; }

        [StringLength(100)]
        [Display(Name = "Created By")]
        public string? AuditId { get; set; }

        [Display(Name = "Created At")]
        public DateTime audittime { get; set; } = DateTime.Now;

        [StringLength(255)]
        [Display(Name = "Blockchain Transaction ID")]
        public string? BlockchainTxId { get; set; }

    }
}

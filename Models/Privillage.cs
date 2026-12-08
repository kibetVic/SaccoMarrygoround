using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

using System.ComponentModel.DataAnnotations;

namespace SACCOBlockChainSystem.Models
{
    public class Privillage
    {
        [Key]
        public int PrivilageId { get; set; }

        /// <summary>
        /// Unique key, always formatted as "Controller.Action".
        /// Examples: "Home.Index", "LoanMvc.Apply", "Reports.Index".
        /// </summary>
        [Required]
        [StringLength(150)]
        public string Name { get; set; } = string.Empty;

        /// <summary>Controller name — e.g. "LoanMvc".</summary>
        [Required]
        [StringLength(100)]
        public string Controller { get; set; } = string.Empty;

        /// <summary>Action name — e.g. "Apply".</summary>
        [Required]
        [StringLength(100)]
        public string Action { get; set; } = string.Empty;

        /// <summary>Friendly description shown on the config page.</summary>
        [StringLength(250)]
        public string? Description { get; set; }

        /// <summary>UI grouping — e.g. "Loans", "Reports", "System Setups".</summary>
        [StringLength(100)]
        public string? Module { get; set; }

        public bool IsActive { get; set; } = true;

        public string? CreatedBy { get; set; }
        public DateTime DateCreated { get; set; } = DateTime.Now;
        public string? UpdatedBy { get; set; }
        public DateTime? DateUpdated { get; set; }
    }

    // Maps a Role to a Privilege for a specific Company (OrganizationCode).
    // Presence of a row  =  "this role has this privilege in this company".
    public class RolePrivilege
    {
        [Key]
        public int RolePrivilegeId { get; set; }

        [Required]
        public int RoleId { get; set; }

        [Required]
        public int PrivilageId { get; set; }

        //public string OrganizationCode { get; set; } = string.Empty;
        public string? CreatedBy { get; set; }
        public DateTime DateCreated { get; set; } = DateTime.Now;
        public string? UpdatedBy { get; set; }
        public DateTime? DateUpdated { get; set; }

        // Navigation
        [ForeignKey(nameof(RoleId))]
        public UserRole? Role { get; set; }

        [ForeignKey(nameof(PrivilageId))]
        public Privillage? Privilege { get; set; }
    }
}
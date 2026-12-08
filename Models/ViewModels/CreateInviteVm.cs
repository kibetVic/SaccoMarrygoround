using System.ComponentModel.DataAnnotations;

namespace SACCOBlockChainSystem.Models.ViewModels
{
    public class CreateInviteVm
    {
        [Required, EmailAddress]
        [Display(Name = "Email Address")]
        public string Email { get; set; } = null!;

        [Phone]
        [Display(Name = "Phone")]
        public string? Phone { get; set; }

        [Required]
        [Display(Name = "Role")]
        public string UserGroup { get; set; } = null!;

        [Required]
        [Display(Name = "Company")]
        public string CompanyCode { get; set; } = null!;

        [Display(Name = "Department")]
        public string? Department { get; set; }

        [Display(Name = "Sub County")]
        public string? SubCounty { get; set; }

        [Display(Name = "Ward")]
        public string? Ward { get; set; }

        public int? SubCountyId { get; set; }
        public int? WardId { get; set; }

    }
    public class AcceptInviteVm
    {
        [Required]
        public string Token { get; set; } = null!;

        [Required(ErrorMessage = "Username is required")]
        [StringLength(100, MinimumLength = 2, ErrorMessage = "Username must be between 2 and 100 characters.")]
        [Display(Name = "Username")]
        public string UserName { get; set; } = null!;

        [Required(ErrorMessage = "Password is required")]
        [StringLength(100, MinimumLength = 8, ErrorMessage = "Password must be at least 8 characters.")]
        [RegularExpression(
            @"^(?=.*[A-Za-z])(?=.*\d)(?=.*[^A-Za-z0-9]).{8,}$",
            ErrorMessage = "Password must contain at least 1 letter, 1 number, and 1 special character.")]
        [DataType(DataType.Password)]
        [Display(Name = "Password")]
        public string Password { get; set; } = null!;

        [Required, DataType(DataType.Password)]
        [Compare("Password", ErrorMessage = "Passwords do not match")]
        [Display(Name = "Confirm Password")]
        public string ConfirmPassword { get; set; } = null!;

        // Read-only context, populated server-side
        public string? Email { get; set; }
        public string? CompanyName { get; set; }
        public string? UserGroup { get; set; }

        [Required(ErrorMessage = "Passport photo is required.")]
        public IFormFile? PassportPhoto { get; set; }

        [Required(ErrorMessage = "ID front image is required.")]
        public IFormFile? IdFront { get; set; }

        [Required(ErrorMessage = "ID back image is required.")]
        public IFormFile? IdBack { get; set; }
        public string? PassportPhotoPath { get; set; }
        public string? IdFrontPath { get; set; }
        public string? IdBackPath { get; set; }
    }
}
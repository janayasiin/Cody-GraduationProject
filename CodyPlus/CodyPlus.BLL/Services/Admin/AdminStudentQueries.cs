using CodyPlus.DAL.Data;
using CodyPlus.DAL.Models;

namespace CodyPlus.BLL.Services.Admin;

internal static class AdminStudentQueries
{
    public static IQueryable<ApplicationUser> Students(ApplicationDbContext db) => db.Users.Where(user =>
        db.UserRoles.Any(role => role.UserId == user.Id && db.Roles.Any(r => r.Id == role.RoleId && r.NormalizedName == "USER"))
        && !db.UserRoles.Any(role => role.UserId == user.Id && db.Roles.Any(r => r.Id == role.RoleId && r.NormalizedName == "ADMIN")));
}

using AppStore.Core.Data;
using Xunit;

namespace AppStore.UnitTests.Models;

public class JsonRestoreTests
{
    [Fact]
    public void RestoreDefaults_RequiresAdminAndKeepsSavedProfile()
    {
        var dir = Directory.CreateTempSubdirectory();
        string FileIn(string name) => Path.Combine(dir.FullName, name);
        JsonRep Open() => new(null, FileIn("apps"), FileIn("users"), FileIn("links"), FileIn("ratings"));
        try
        {
            var repo = Open();
            var client = new User { Login = "restore-test", FirstName = "Мария" };
            repo.AddUser(client);
            Assert.Throws<UnauthorizedAccessException>(() => repo.RestoreDefaults());
            repo.SetCurrentUser(client.Id);
            Assert.Throws<UnauthorizedAccessException>(() => repo.RestoreDefaults());
            repo.SetCurrentUser(repo.GetAllUsers().First(u => u.Role == UserRole.Admin).Id);
            repo.RestoreDefaults();
            var saved = Open().GetUserByLogin(client.Login);
            Assert.NotNull(saved);
            Assert.Equal(client.Id, saved.Id);
            Assert.Equal(client.FirstName, saved.FirstName);
        }
        finally
        {
            dir.Delete(true);
        }
    }
}

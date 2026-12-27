using AppStore.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace AppStore.UnitTests;

public class StoreSchemaTests
{
    [Fact]
    public void StoreSchemaMapsWalletPurchaseAndSinglePackageWithoutChangingLegacyTables()
    {
        var options = new DbContextOptionsBuilder<PostgreDbContext>().UseNpgsql().Options;
        using var context = new PostgreDbContext(options);
        var model = context.GetService<IDesignTimeModel>().Model;

        IEntityType Table(string name) => Assert.Single(model.GetEntityTypes(), type => type.GetTableName() == name);
        IProperty Column(IEntityType entity, string name, string sqlType)
        {
            var column = Assert.Single(entity.GetProperties(), property => property.GetColumnName() == name);
            Assert.Equal(sqlType, column.GetColumnType());
            Assert.False(column.IsNullable);
            return column;
        }

        Assert.Equal(typeof(decimal), Column(Table("users"), "balance", "numeric(12,2)").ClrType);
        var purchases = Table("purchases");
        Assert.Equal(new[] { "user_id", "app_id" }, purchases.FindPrimaryKey()!.Properties.Select(p => p.GetColumnName()));
        Assert.Contains(purchases.GetIndexes(), index => index.Properties.Select(p => p.GetColumnName()).SequenceEqual(new[] { "app_id" }));
        Assert.Equal(typeof(decimal), Column(purchases, "price_paid", "numeric(12,2)").ClrType);
        Assert.Equal("now()", Column(purchases, "purchased_at", "timestamp with time zone").GetDefaultValueSql());
        Assert.Equal(new[] { "apps", "users" }, purchases.GetForeignKeys().Select(key => key.PrincipalEntityType.GetTableName()).Order());
        Assert.All(purchases.GetForeignKeys(), key => Assert.Equal(DeleteBehavior.Restrict, key.DeleteBehavior));

        var packages = Table("app_packages");
        Assert.Equal("app_id", Assert.Single(packages.FindPrimaryKey()!.Properties).GetColumnName());
        var card = Assert.Single(packages.GetForeignKeys());
        Assert.Equal("apps", card.PrincipalEntityType.GetTableName());
        Assert.Equal(DeleteBehavior.Restrict, card.DeleteBehavior);
        Assert.Equal(typeof(long), Column(packages, "zip_size_bytes", "bigint").ClrType);
        Assert.Equal(typeof(long), Column(packages, "unpacked_size_bytes", "bigint").ClrType);
        Column(packages, "payload_sha256", "character varying(64)");
        Column(packages, "entry_exe_path", "text");
        Assert.NotNull(Table("users_apps"));
    }
}

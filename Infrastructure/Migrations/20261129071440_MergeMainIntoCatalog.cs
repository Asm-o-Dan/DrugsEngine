using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.Migrations
{
    /// <summary>
    /// Сводит базу к модели после слияния main (UpdateDomainModelAndMappings) с веткой каталога.
    /// Модель не меняется (снапшот совпадает), но порядок применения миграций зависит от истории базы:
    /// <list type="bullet">
    /// <item>UpdateDomainModelAndMappings создаёт b-tree индекс IX_Drug_Name, которого в модели нет —
    /// по названию ищет триграммный IX_Drug_Name_trgm, а уникальный (Name, Manufacturer) покрывает точный поиск.</item>
    /// <item>Если база уже прошла миграции каталога, UpdateDomainModelAndMappings применится последней
    /// и вернёт внешний ключ на страну в Restrict; в модели страна необязательна (SET NULL).</item>
    /// </list>
    /// Все операции идемпотентны.
    /// </summary>
    public partial class MergeMainIntoCatalog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX IF EXISTS \"IX_Drug_Name\";");

            migrationBuilder.Sql("ALTER TABLE \"Drug\" DROP CONSTRAINT IF EXISTS \"FK_Drug_Country_CountryCodeId\";");
            migrationBuilder.Sql(
                "ALTER TABLE \"Drug\" ADD CONSTRAINT \"FK_Drug_Country_CountryCodeId\" " +
                "FOREIGN KEY (\"CountryCodeId\") REFERENCES \"Country\" (\"Code\") ON DELETE SET NULL;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Возвращаем состояние сразу после UpdateDomainModelAndMappings + миграций каталога на чистой базе:
            // индекс IX_Drug_Name восстанавливаем, внешний ключ там уже был SET NULL.
            migrationBuilder.Sql("CREATE INDEX IF NOT EXISTS \"IX_Drug_Name\" ON \"Drug\" (\"Name\");");
        }
    }
}

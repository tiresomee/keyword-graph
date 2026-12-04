using Microsoft.EntityFrameworkCore;

namespace KeywordGraph.Api.Data;

/// <summary>
/// EnsureCreated() створює схему лише для порожньої бази й нічого не змінює в існуючій. Тому таблиці, додані пізніше
/// (автори), створюються тут, якщо їх ще немає. На новій базі всі таблиці вже створив EnsureCreated, і цей код нічого не робить.
/// </summary>
public static class SchemaPatch
{
    private const string Authors = @"
IF OBJECT_ID(N'[Authors]', N'U') IS NULL
BEGIN
    CREATE TABLE [Authors] (
        [Id] int NOT NULL IDENTITY,
        [Name] nvarchar(300) NOT NULL,
        [NormKey] nvarchar(200) NOT NULL,
        CONSTRAINT [PK_Authors] PRIMARY KEY ([Id])
    );
    CREATE UNIQUE INDEX [IX_Authors_NormKey] ON [Authors] ([NormKey]);
END";

    private const string ArticleAuthors = @"
IF OBJECT_ID(N'[ArticleAuthors]', N'U') IS NULL
BEGIN
    CREATE TABLE [ArticleAuthors] (
        [Id] int NOT NULL IDENTITY,
        [ArticleId] int NOT NULL,
        [AuthorId] int NOT NULL,
        [Position] int NOT NULL,
        CONSTRAINT [PK_ArticleAuthors] PRIMARY KEY ([Id]),
        CONSTRAINT [FK_ArticleAuthors_Articles_ArticleId] FOREIGN KEY ([ArticleId]) REFERENCES [Articles] ([Id]) ON DELETE CASCADE,
        CONSTRAINT [FK_ArticleAuthors_Authors_AuthorId] FOREIGN KEY ([AuthorId]) REFERENCES [Authors] ([Id]) ON DELETE CASCADE
    );
    CREATE UNIQUE INDEX [IX_ArticleAuthors_ArticleId_AuthorId] ON [ArticleAuthors] ([ArticleId], [AuthorId]);
    CREATE INDEX [IX_ArticleAuthors_AuthorId] ON [ArticleAuthors] ([AuthorId]);
END";

    public static void Apply(DbContext db)
    {
        db.Database.ExecuteSqlRaw(Authors);
        db.Database.ExecuteSqlRaw(ArticleAuthors);
    }
}

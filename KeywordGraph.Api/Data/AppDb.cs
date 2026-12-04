using Microsoft.EntityFrameworkCore;

namespace KeywordGraph.Api.Data;

public class AppDb : DbContext
{
    public AppDb(DbContextOptions<AppDb> options) : base(options) { }

    public DbSet<Corpus> Corpora => Set<Corpus>();
    public DbSet<Journal> Journals => Set<Journal>();
    public DbSet<Article> Articles => Set<Article>();
    public DbSet<AuthorKeyword> AuthorKeywords => Set<AuthorKeyword>();
    public DbSet<Author> Authors => Set<Author>();
    public DbSet<ArticleAuthor> ArticleAuthors => Set<ArticleAuthor>();
    public DbSet<Run> Runs => Set<Run>();
    public DbSet<Concept> Concepts => Set<Concept>();
    public DbSet<ConceptForm> ConceptForms => Set<ConceptForm>();
    public DbSet<ExtractedKeyword> ExtractedKeywords => Set<ExtractedKeyword>();
    public DbSet<CandidateScore> CandidateScores => Set<CandidateScore>();
    public DbSet<ConceptEdge> ConceptEdges => Set<ConceptEdge>();
    public DbSet<MetricRow> Metrics => Set<MetricRow>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        // SQL Server забороняє множинні каскадні шляхи, тому всі зв'язки — NoAction,
        // а каскадне видалення явно ввімкнено лише там, де воно потрібне.
        b.Entity<Corpus>().HasIndex(x => x.Name).IsUnique();
        b.Entity<Journal>().HasIndex(x => x.Name).IsUnique();

        b.Entity<Article>().HasIndex(x => new { x.CorpusId, x.ContentHash }).IsUnique();
        b.Entity<Article>().HasIndex(x => x.Year);
        b.Entity<Article>().HasIndex(x => x.Lang);
        b.Entity<Article>().HasOne(x => x.Corpus).WithMany(c => c.Articles).HasForeignKey(x => x.CorpusId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<Article>().HasOne(x => x.Journal).WithMany(j => j.Articles).HasForeignKey(x => x.JournalId).OnDelete(DeleteBehavior.NoAction);
        b.Entity<Article>().Property(x => x.Title).HasMaxLength(1000);
        b.Entity<Article>().Property(x => x.ContentHash).HasMaxLength(64);
        b.Entity<Article>().Property(x => x.FileKey).HasMaxLength(300);

        b.Entity<AuthorKeyword>().HasOne(x => x.Article).WithMany(a => a.AuthorKeywords).HasForeignKey(x => x.ArticleId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<AuthorKeyword>().Property(x => x.Form).HasMaxLength(300);

        b.Entity<Author>().HasIndex(x => x.NormKey).IsUnique();
        b.Entity<Author>().Property(x => x.Name).HasMaxLength(300);
        b.Entity<Author>().Property(x => x.NormKey).HasMaxLength(200);
        b.Entity<ArticleAuthor>().HasIndex(x => new { x.ArticleId, x.AuthorId }).IsUnique();
        b.Entity<ArticleAuthor>().HasOne(x => x.Article).WithMany(a => a.Authors).HasForeignKey(x => x.ArticleId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<ArticleAuthor>().HasOne(x => x.Author).WithMany(a => a.Articles).HasForeignKey(x => x.AuthorId).OnDelete(DeleteBehavior.Cascade);

        b.Entity<Run>().HasOne(x => x.Corpus).WithMany().HasForeignKey(x => x.CorpusId).OnDelete(DeleteBehavior.NoAction);
        b.Entity<Run>().HasIndex(x => x.JobId);

        b.Entity<Concept>().HasOne(x => x.Run).WithMany(r => r.Concepts).HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<Concept>().HasIndex(x => new { x.RunId, x.Label });
        b.Entity<Concept>().Property(x => x.Label).HasMaxLength(400);

        b.Entity<ConceptForm>().HasOne(x => x.Concept).WithMany(c => c.Forms).HasForeignKey(x => x.ConceptId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<ConceptForm>().Property(x => x.Form).HasMaxLength(400);
        b.Entity<ConceptForm>().Property(x => x.Lang).HasMaxLength(8);

        b.Entity<ExtractedKeyword>().HasOne(x => x.Run).WithMany().HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<ExtractedKeyword>().HasOne(x => x.Article).WithMany().HasForeignKey(x => x.ArticleId).OnDelete(DeleteBehavior.NoAction);
        b.Entity<ExtractedKeyword>().HasOne(x => x.Concept).WithMany().HasForeignKey(x => x.ConceptId).OnDelete(DeleteBehavior.NoAction);
        b.Entity<ExtractedKeyword>().HasIndex(x => new { x.RunId, x.ConceptId });
        b.Entity<ExtractedKeyword>().HasIndex(x => new { x.RunId, x.ArticleId });
        b.Entity<ExtractedKeyword>().Property(x => x.Form).HasMaxLength(400);

        b.Entity<CandidateScore>().HasOne(x => x.Run).WithMany().HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<CandidateScore>().HasOne(x => x.Article).WithMany().HasForeignKey(x => x.ArticleId).OnDelete(DeleteBehavior.NoAction);
        b.Entity<CandidateScore>().HasIndex(x => new { x.RunId, x.ArticleId });
        b.Entity<CandidateScore>().Property(x => x.Form).HasMaxLength(400);

        b.Entity<ConceptEdge>().HasOne(x => x.Run).WithMany().HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<ConceptEdge>().HasOne(x => x.Source).WithMany().HasForeignKey(x => x.SourceId).OnDelete(DeleteBehavior.NoAction);
        b.Entity<ConceptEdge>().HasOne(x => x.Target).WithMany().HasForeignKey(x => x.TargetId).OnDelete(DeleteBehavior.NoAction);
        b.Entity<ConceptEdge>().HasIndex(x => new { x.RunId, x.SourceId });
        b.Entity<ConceptEdge>().HasIndex(x => new { x.RunId, x.TargetId });

        b.Entity<MetricRow>().HasOne(x => x.Run).WithMany().HasForeignKey(x => x.RunId).OnDelete(DeleteBehavior.Cascade);
        b.Entity<MetricRow>().Property(x => x.Stage).HasMaxLength(32);
        b.Entity<MetricRow>().Property(x => x.Name).HasMaxLength(64);
        b.Entity<MetricRow>().Property(x => x.Variant).HasMaxLength(128);
    }
}

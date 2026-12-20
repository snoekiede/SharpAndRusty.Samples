using LibraryReference.Api.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace LibraryReference.Api.Data;

public sealed class LibraryDbContext(DbContextOptions<LibraryDbContext> options) : DbContext(options)
{
    public const string UniqueActiveUserEmailIndex = "idx_unique_active_user_email";
    public const string OneActiveBorrowPerBookIndex = "idx_one_active_borrow_per_book";

    public DbSet<Book> Books => Set<Book>();
    public DbSet<User> Users => Set<User>();
    public DbSet<BorrowedBook> BorrowedBooks => Set<BorrowedBook>();
    public DbSet<Reminder> Reminders => Set<Reminder>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Book>(entity =>
        {
            entity.ToTable("books");
            entity.HasKey(b => b.Id);

            entity.Property(b => b.Id)
                .HasColumnName("id")
                .UseIdentityByDefaultColumn();

            entity.Property(b => b.Title)
                .HasColumnName("title")
                .HasMaxLength(255)
                .IsRequired();

            entity.Property(b => b.Author)
                .HasColumnName("author")
                .HasMaxLength(255)
                .IsRequired();

            entity.Property(b => b.Description)
                .HasColumnName("description");

            entity.Property(b => b.YearOfPublication)
                .HasColumnName("year_of_publication");

            entity.Property(b => b.Available)
                .HasColumnName("available")
                .HasDefaultValue(true)
                .IsRequired();

            entity.Property(b => b.CreatedAt)
                .HasColumnName("created_at")
                .HasDefaultValueSql("CURRENT_TIMESTAMP")
                .IsRequired();

            entity.Property(b => b.UpdatedAt)
                .HasColumnName("updated_at")
                .HasDefaultValueSql("CURRENT_TIMESTAMP")
                .IsRequired();

            entity.Property(b => b.DeletedAt)
                .HasColumnName("deleted_at");

            entity.Property(b => b.Version)
                .IsRowVersion();

            entity.HasIndex(b => b.DeletedAt)
                .HasDatabaseName("idx_books_deleted_at");
        });

        modelBuilder.Entity<User>(entity =>
        {
            entity.ToTable("users");
            entity.HasKey(u => u.Id);

            entity.Property(u => u.Id)
                .HasColumnName("id")
                .UseIdentityByDefaultColumn();

            entity.Property(u => u.FullName)
                .HasColumnName("full_name")
                .HasMaxLength(255)
                .IsRequired();

            entity.Property(u => u.Email)
                .HasColumnName("email")
                .HasMaxLength(255)
                .IsRequired();

            entity.Property(u => u.PasswordHash)
                .HasColumnName("password_hash")
                .IsRequired();

            entity.Property(u => u.Role)
                .HasColumnName("role")
                .HasConversion<string>()
                .HasMaxLength(32)
                .HasDefaultValue(UserRole.Reader)
                .IsRequired();

            entity.Property(u => u.IsActive)
                .HasColumnName("is_active")
                .HasDefaultValue(true)
                .IsRequired();

            entity.Property(u => u.CreatedAt)
                .HasColumnName("created_at")
                .HasDefaultValueSql("CURRENT_TIMESTAMP")
                .IsRequired();

            entity.Property(u => u.UpdatedAt)
                .HasColumnName("updated_at")
                .HasDefaultValueSql("CURRENT_TIMESTAMP")
                .IsRequired();

            entity.Property(u => u.DeletedAt)
                .HasColumnName("deleted_at");

            entity.HasIndex(u => u.DeletedAt)
                .HasDatabaseName("idx_users_deleted_at");

            // Partial unique index: soft-deleted users' emails can be reused by new active users.
            entity.HasIndex(u => u.Email)
                .HasDatabaseName(UniqueActiveUserEmailIndex)
                .IsUnique()
                .HasFilter("deleted_at IS NULL");
        });

        modelBuilder.Entity<BorrowedBook>(entity =>
        {
            entity.ToTable("borrowed_books");
            entity.HasKey(bb => bb.Id);

            entity.Property(bb => bb.Id)
                .HasColumnName("id")
                .UseIdentityByDefaultColumn();

            entity.Property(bb => bb.BookId)
                .HasColumnName("book_id")
                .IsRequired();

            entity.Property(bb => bb.UserId)
                .HasColumnName("user_id")
                .IsRequired();

            entity.Property(bb => bb.BorrowedAt)
                .HasColumnName("borrowed_at")
                .HasDefaultValueSql("CURRENT_TIMESTAMP")
                .IsRequired();

            entity.Property(bb => bb.DueDate)
                .HasColumnName("due_date")
                .IsRequired();

            entity.Property(bb => bb.ReturnedAt)
                .HasColumnName("returned_at");

            entity.Property(bb => bb.ReturnedByUserId)
                .HasColumnName("returned_by_user_id");

            // Audit link only: restrict so the recording user's row can never be hard-deleted from under the loan history.
            entity.HasOne<User>()
                .WithMany()
                .HasForeignKey(bb => bb.ReturnedByUserId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(bb => bb.Book)
                .WithMany(b => b.BorrowRecords)
                .HasForeignKey(bb => bb.BookId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(bb => bb.User)
                .WithMany(u => u.BorrowRecords)
                .HasForeignKey(bb => bb.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasIndex(bb => bb.UserId)
                .HasDatabaseName("idx_borrowed_books_user_id");

            entity.HasIndex(bb => bb.BookId)
                .HasDatabaseName("idx_borrowed_books_book_id");

            // Partial unique index: at most one active (unreturned) loan per book.
            entity.HasIndex(bb => bb.BookId)
                .HasDatabaseName(OneActiveBorrowPerBookIndex)
                .IsUnique()
                .HasFilter("returned_at IS NULL");
        });

        modelBuilder.Entity<Reminder>(entity =>
        {
            entity.ToTable("reminders");
            entity.HasKey(r => r.Id);

            entity.Property(r => r.Id)
                .HasColumnName("id")
                .UseIdentityByDefaultColumn();

            entity.Property(r => r.UserId)
                .HasColumnName("user_id")
                .IsRequired();

            entity.Property(r => r.BookId)
                .HasColumnName("book_id");

            entity.Property(r => r.SentByUserId)
                .HasColumnName("sent_by_user_id")
                .IsRequired();

            entity.Property(r => r.Message)
                .HasColumnName("message")
                .IsRequired();

            entity.Property(r => r.CreatedAt)
                .HasColumnName("created_at")
                .HasDefaultValueSql("CURRENT_TIMESTAMP")
                .IsRequired();

            entity.Property(r => r.ReadAt)
                .HasColumnName("read_at");

            entity.HasOne(r => r.User)
                .WithMany(u => u.ReceivedReminders)
                .HasForeignKey(r => r.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(r => r.Book)
                .WithMany()
                .HasForeignKey(r => r.BookId)
                .OnDelete(DeleteBehavior.SetNull);

            entity.HasOne(r => r.SentByUser)
                .WithMany()
                .HasForeignKey(r => r.SentByUserId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasIndex(r => r.UserId)
                .HasDatabaseName("idx_reminders_user_id");
        });
    }
}

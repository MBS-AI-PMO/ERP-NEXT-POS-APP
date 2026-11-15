using TillPOS.Core.Customers;

namespace TillPOS.Data;

/// <summary>The till's copy of ERPNext's customers (kept by the Customer feed), searched offline.</summary>
public sealed class CustomerStore(TillDb db) : ICustomerDirectory
{
    public void Upsert(IEnumerable<TillCustomer> customers)
    {
        using var c = db.Open();
        using var tx = c.BeginTransaction();
        foreach (var x in customers)
            c.Exec(tx, """
                INSERT INTO customer (name, customer_name, mobile, mobile_digits, member_no, customer_group)
                VALUES (@n, @cn, @m, @md, @mem, @g)
                ON CONFLICT(name) DO UPDATE SET customer_name = excluded.customer_name, mobile = excluded.mobile,
                    mobile_digits = excluded.mobile_digits, member_no = excluded.member_no, customer_group = excluded.customer_group
                """,
                ("@n", x.Id), ("@cn", x.Name), ("@m", x.Mobile), ("@md", x.Mobile is null ? null : CustomerCodes.NationalDigits(x.Mobile)),
                ("@mem", x.MemberNo?.Trim().ToUpperInvariant()), ("@g", x.Group));
        tx.Commit();
    }

    public void Delete(string id)
    {
        using var c = db.Open();
        c.Exec(null, "DELETE FROM customer WHERE name = @n", ("@n", id));
    }

    public int Count()
    {
        using var c = db.Open();
        return Convert.ToInt32(c.Scalar(null, "SELECT COUNT(*) FROM customer"), System.Globalization.CultureInfo.InvariantCulture);
    }

    public TillCustomer? Find(string id) => One("WHERE name = @p", id);

    public TillCustomer? FindByMemberNo(string memberNo) => One("WHERE member_no = @p", memberNo.Trim().ToUpperInvariant());

    public IReadOnlyList<TillCustomer> Search(string text, int limit = 30)
    {
        var t = text.Trim();
        if (t.Length == 0) return All(limit);
        if (CustomerCodes.IsMemberCode(t)) return FindByMemberNo(t) is { } member ? [member] : [];
        var digits = CustomerCodes.NationalDigits(t);
        using var c = db.Open();
        // Three or more digits: a phone number or its last digits. Names match any part, any case.
        return c.Query($"""
            SELECT name, customer_name, mobile, member_no, customer_group FROM customer
            WHERE customer_name LIKE @like ESCAPE '\' {(digits.Length >= 3 ? "OR mobile_digits LIKE @digits OR member_no LIKE @digits" : "")}
            ORDER BY customer_name COLLATE NOCASE LIMIT @l
            """, Read, ("@like", "%" + Escape(t) + "%"), ("@digits", "%" + digits + "%"), ("@l", limit));
    }

    private IReadOnlyList<TillCustomer> All(int limit)
    {
        using var c = db.Open();
        return c.Query("SELECT name, customer_name, mobile, member_no, customer_group FROM customer ORDER BY customer_name COLLATE NOCASE LIMIT @l",
            Read, ("@l", limit));
    }

    private TillCustomer? One(string where, string value)
    {
        using var c = db.Open();
        return c.Query($"SELECT name, customer_name, mobile, member_no, customer_group FROM customer {where}", Read, ("@p", value)).FirstOrDefault();
    }

    private static TillCustomer Read(Microsoft.Data.Sqlite.SqliteDataReader r) => new(r.GetString(0), r.GetString(1),
        r.IsDBNull(2) ? null : r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.IsDBNull(4) ? null : r.GetString(4));

    private static string Escape(string s) => s.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_");
}

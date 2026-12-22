namespace RadioEncoder.Web.Accounts;

/// <summary>Du moins au plus de droits : chaque rôle a aussi ceux des précédents.</summary>
public enum Role
{
    Viewer,
    Operator,
    Admin,
}

/// <summary>Le code n'est jamais conservé, seulement son empreinte.</summary>
public sealed record Account(string Id, string Name, Role Role, byte[] Salt, byte[] Hash);

namespace Saas.Infrastructure.Demo;

/// <summary>Everyday Nigerian names (Yoruba, Igbo, Hausa, Edo, Efik and English given names) for demo people.</summary>
public static class DemoNames
{
    public static readonly IReadOnlyList<string> Female =
    [
        "Adaeze", "Chiamaka", "Ngozi", "Funmilayo", "Folake", "Aisha", "Zainab", "Hauwa", "Amina", "Blessing", "Esther", "Grace", "Joy",
        "Temitope", "Oluwaseun", "Yetunde", "Bukola", "Kemi", "Titilayo", "Ifeoma", "Chioma", "Nkechi", "Obiageli", "Ebere", "Uchechi",
        "Fatima", "Khadija", "Rukayat", "Halima", "Precious", "Favour", "Mercy", "Deborah", "Ruth", "Eniola", "Damilola", "Mojisola",
        "Osas", "Efe", "Ese", "Itohan", "Imaobong", "Ekaette", "Nneka", "Somto", "Tolulope", "Morenike", "Ayomide", "Oyinkansola", "Habiba",
    ];

    public static readonly IReadOnlyList<string> Male =
    [
        "Chinedu", "Emeka", "Obinna", "Ikenna", "Chukwuemeka", "Tunde", "Babatunde", "Olumide", "Segun", "Adewale", "Kayode", "Femi",
        "Ibrahim", "Musa", "Abdullahi", "Usman", "Aliyu", "Sani", "Yusuf", "Daniel", "Samuel", "David", "Joseph", "Emmanuel", "Michael",
        "Oluwafemi", "Damilare", "Tobi", "Ayodeji", "Kelechi", "Uche", "Nnamdi", "Chibuike", "Osagie", "Efosa", "Osaro", "Etim", "Effiong",
        "Bassey", "Ifeanyi", "Somtochukwu", "Abubakar", "Bello", "Gbenga", "Rotimi", "Victor", "Godwin", "Peter", "Anthony", "Hassan",
    ];

    public static readonly IReadOnlyList<string> Surnames =
    [
        "Adeyemi", "Okafor", "Okonkwo", "Balogun", "Abubakar", "Bello", "Eze", "Nwosu", "Ogunleye", "Adebayo", "Ibrahim", "Mohammed",
        "Olawale", "Chukwu", "Obi", "Afolabi", "Oyelaran", "Akinola", "Ojo", "Babatunde", "Usman", "Danjuma", "Okoro", "Uchenna",
        "Nwachukwu", "Ekwueme", "Osagie", "Igbinedion", "Etim", "Bassey", "Ekpo", "Lawal", "Salami", "Oladipo", "Fashola", "Adeleke",
        "Onyekachi", "Anyanwu", "Ogbonna", "Iheanacho", "Yakubu", "Garba", "Suleiman", "Okeke", "Ezeh", "Akande", "Ayodele", "Ogundipe",
        "Edet", "Effiong", "Umoh", "Okpara", "Ndukwe", "Amadi", "Ihejirika", "Olatunji", "Oyebanji", "Ilori", "Adekunle", "Ajayi",
    ];

    public static readonly IReadOnlyList<string> Streets =
    [
        "Allen Avenue, Ikeja", "Adeola Odeku Street, Victoria Island", "Admiralty Way, Lekki", "Ogudu Road, Ojota", "Awolowo Road, Ikoyi",
        "Herbert Macaulay Way, Yaba", "Opebi Road, Ikeja", "Agege Motor Road, Mushin", "Isheri Road, Ojodu", "Ikorodu Road, Maryland",
        "Bode Thomas Street, Surulere", "Akin Adesola Street, Victoria Island", "Obafemi Awolowo Way, Ikeja", "Lekki-Epe Expressway, Ajah",
        "Ago Palace Way, Okota", "Iju Road, Ifako", "Ipaja Road, Egbeda", "Ikotun-Egbe Road, Ikotun", "Badagry Expressway, Festac", "Ojuelegba Road, Surulere",
    ];

    /// <summary>A Nigerian mobile number (0803..., 0806..., 0813..., 0703..., 0905...) from the random source.</summary>
    public static string Phone(Random rng)
    {
        string[] prefixes = ["0803", "0806", "0813", "0816", "0703", "0706", "0805", "0807", "0815", "0905", "0802", "0808", "0812"];
        return prefixes[rng.Next(prefixes.Length)] + rng.Next(0, 10_000_000).ToString("D7");
    }
}

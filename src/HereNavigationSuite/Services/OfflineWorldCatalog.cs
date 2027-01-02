using System;
using System.Collections.Generic;
using System.Globalization;

namespace HereNavigationSuite.Services
{
    public sealed class OfflineRegionNode
    {
        public string Id;
        public string Name;
        public string Subtitle;
        public string PathLabel;
        public double Lat;
        public double Lon;
        public List<OfflineRegionNode> Children = new List<OfflineRegionNode>();
    }

    public static class OfflineWorldCatalog
    {
        private static List<OfflineRegionNode> _cachedRoots;

        public static List<OfflineRegionNode> GetWorldHierarchy()
        {
            if (_cachedRoots != null) return _cachedRoots;

            var roots = new List<OfflineRegionNode>();

            // 1. ASIA (48 countries — India with all 28 States + 8 UTs + all 36 Maharashtra Districts + major districts)
            var asia = MakeNode("c_asia", "Asia", "", 29.8406, 89.2967);
            var india = BuildIndiaNode();
            asia.Children.Add(india);
            AddCountries(asia, "as", new string[]
            {
                "af|Afghanistan|Kabul|34.5553|69.2075",
                "am|Armenia|Yerevan|40.1792|44.4991",
                "az|Azerbaijan|Baku|40.4093|49.8671",
                "bh|Bahrain|Manama|26.2285|50.5860",
                "bd|Bangladesh|Dhaka, Chattogram, Sylhet|23.8103|90.4125",
                "bt|Bhutan|Thimphu, Paro|27.4728|89.6393",
                "bn|Brunei|Bandar Seri Begawan|4.9031|114.9398",
                "kh|Cambodia|Phnom Penh, Siem Reap|11.5564|104.9282",
                "cn|China|Beijing, Shanghai, Shenzhen, Guangzhou|35.8617|104.1954",
                "cy|Cyprus|Nicosia, Limassol|35.1856|33.3823",
                "ge|Georgia|Tbilisi, Batumi|41.7151|44.8271",
                "id|Indonesia|Jakarta, Bali, Surabaya| -6.2088|106.8456",
                "ir|Iran|Tehran, Isfahan|35.6892|51.3890",
                "iq|Iraq|Baghdad, Basra|33.3152|44.3661",
                "il|Israel|Tel Aviv, Jerusalem|32.0853|34.7818",
                "jp|Japan|Tokyo, Osaka, Kyoto, Sapporo|35.6762|139.6503",
                "jo|Jordan|Amman, Petra|31.9454|35.9284",
                "kz|Kazakhstan|Astana, Almaty|51.1694|71.4491",
                "kw|Kuwait|Kuwait City|29.3759|47.9774",
                "kg|Kyrgyzstan|Bishkek|42.8746|74.5698",
                "la|Laos|Vientiane, Luang Prabang|17.9757|102.6331",
                "lb|Lebanon|Beirut|33.8938|35.5018",
                "my|Malaysia|Kuala Lumpur, Penang, Johor Bahru|3.1390|101.6869",
                "mv|Maldives|Male|4.1755|73.5093",
                "mn|Mongolia|Ulaanbaatar|47.8864|106.9057",
                "mm|Myanmar|Yangon, Mandalay, Naypyidaw|16.8409|96.1735",
                "np|Nepal|Kathmandu, Pokhara, Biratnagar|27.7172|85.3240",
                "kp|North Korea|Pyongyang|39.0392|125.7625",
                "om|Oman|Muscat, Salalah|23.5880|58.3829",
                "pk|Pakistan|Islamabad, Karachi, Lahore|30.3753|69.3451",
                "ps|Palestine|Ramallah, Gaza|31.9038|35.2034",
                "ph|Philippines|Manila, Cebu, Davao|14.5995|120.9842",
                "qa|Qatar|Doha|25.2854|51.5310",
                "sa|Saudi Arabia|Riyadh, Jeddah, Makkah, Madinah|24.7136|46.6753",
                "sg|Singapore|Singapore Island|1.3521|103.8198",
                "kr|South Korea|Seoul, Busan, Incheon|37.5665|126.9780",
                "lk|Sri Lanka|Colombo, Kandy, Galle|6.9271|79.8612",
                "sy|Syria|Damascus, Aleppo|33.5138|36.2765",
                "tj|Tajikistan|Dushanbe|38.5598|68.7870",
                "th|Thailand|Bangkok, Chiang Mai, Phuket|13.7563|100.5018",
                "tl|Timor-Leste|Dili|-8.5569|125.5603",
                "tr|Turkey|Istanbul, Ankara, Izmir|39.9334|32.8597",
                "tm|Turkmenistan|Ashgabat|37.9601|58.3261",
                "ae|United Arab Emirates|Dubai, Abu Dhabi, Sharjah|25.2048|55.2708",
                "uz|Uzbekistan|Tashkent, Samarkand|41.2995|69.2401",
                "vn|Vietnam|Hanoi, Ho Chi Minh City, Da Nang|21.0278|105.8342",
                "ye|Yemen|Sanaa, Aden|15.3694|44.1910"
            });
            AttachSubRegions(FindChild(asia, "as_ae"), "ae", new string[] {
                "dxb|Dubai|Dubai Metro|25.2048|55.2708",
                "auh|Abu Dhabi|Abu Dhabi & Al Ain|24.4539|54.3773",
                "shj|Sharjah|Sharjah|25.3463|55.4209",
                "ajm|Ajman|Ajman|25.4052|55.5136",
                "fuj|Fujairah|Fujairah|25.1288|56.3265",
                "rak|Ras Al Khaimah|RAK|25.8007|55.9762",
                "uaq|Umm Al Quwain|UAQ|25.5647|55.5552"
            });
            AttachSubRegions(FindChild(asia, "as_jp"), "jp", new string[] {
                "tokyo|Tokyo|Greater Tokyo|35.6762|139.6503",
                "osaka|Osaka|Osaka Metro|34.6937|135.5023",
                "kyoto|Kyoto|Kyoto|35.0116|135.7681",
                "hokkaido|Hokkaido|Sapporo|43.0618|141.3545",
                "aichi|Aichi|Nagoya|35.1815|136.9066",
                "fukuoka|Fukuoka|Fukuoka|33.5902|130.4017",
                "kanagawa|Kanagawa|Yokohama|35.4437|139.6380",
                "okinawa|Okinawa|Naha|26.2124|127.6809"
            });
            SortChildrenAlphaKeepFirst(asia, "as_in");
            asia.Subtitle = asia.Children.Count + " countries";
            roots.Add(asia);

            // 2. EUROPE (45 countries)
            var europe = MakeNode("c_europe", "Europe", "", 50.1109, 8.6821);
            AddCountries(europe, "eu", new string[]
            {
                "al|Albania|Tirana|41.3275|19.8187",
                "ad|Andorra|Andorra la Vella|42.5063|1.5218",
                "at|Austria|Vienna, Salzburg, Innsbruck|48.2082|16.3738",
                "by|Belarus|Minsk|53.9006|27.5590",
                "be|Belgium|Brussels, Antwerp, Bruges|50.8503|4.3517",
                "ba|Bosnia and Herzegovina|Sarajevo|43.8563|18.4131",
                "bg|Bulgaria|Sofia, Plovdiv|42.6977|23.3219",
                "hr|Croatia|Zagreb, Split, Dubrovnik|45.8150|15.9819",
                "cz|Czechia|Prague, Brno|50.0755|14.4378",
                "dk|Denmark|Copenhagen, Aarhus|55.6761|12.5683",
                "ee|Estonia|Tallinn|59.4370|24.7536",
                "fi|Finland|Helsinki, Espoo, Tampere|60.1699|24.9384",
                "fr|France|Paris, Lyon, Marseille, Nice|48.8566|2.3522",
                "de|Germany|Berlin, Munich, Frankfurt, Hamburg|52.5200|13.4050",
                "gr|Greece|Athens, Thessaloniki, Crete|37.9838|23.7275",
                "hu|Hungary|Budapest|47.4979|19.0402",
                "is|Iceland|Reykjavik|64.1466|-21.9426",
                "ie|Ireland|Dublin, Cork, Galway|53.3498|-6.2603",
                "it|Italy|Rome, Milan, Venice, Florence|41.9028|12.4964",
                "xk|Kosovo|Pristina|42.6629|21.1655",
                "lv|Latvia|Riga|56.9496|24.1052",
                "li|Liechtenstein|Vaduz|47.1410|9.5209",
                "lt|Lithuania|Vilnius|54.6872|25.2797",
                "lu|Luxembourg|Luxembourg City|49.6116|6.1319",
                "mt|Malta|Valletta|35.8989|14.5146",
                "md|Moldova|Chisinau|47.0105|28.8638",
                "mc|Monaco|Monte Carlo|43.7384|7.4246",
                "me|Montenegro|Podgorica, Kotor|42.4304|19.2594",
                "nl|Netherlands|Amsterdam, Rotterdam, Utrecht|52.3676|4.9041",
                "mk|North Macedonia|Skopje|41.9973|21.4280",
                "no|Norway|Oslo, Bergen, Tromso|59.9139|10.7522",
                "pl|Poland|Warsaw, Krakow, Gdansk|52.2297|21.0122",
                "pt|Portugal|Lisbon, Porto, Faro|38.7223|-9.1393",
                "ro|Romania|Bucharest, Cluj-Napoca|44.4268|26.1025",
                "ru|Russia|Moscow, Saint Petersburg, Kazan|55.7558|37.6173",
                "sm|San Marino|San Marino|43.9424|12.4578",
                "rs|Serbia|Belgrade, Novi Sad|44.7866|20.4489",
                "sk|Slovakia|Bratislava|48.1486|17.1077",
                "si|Slovenia|Ljubljana|46.0569|14.5058",
                "es|Spain|Madrid, Barcelona, Seville, Valencia|40.4168|-3.7038",
                "se|Sweden|Stockholm, Gothenburg, Malmo|59.3293|18.0686",
                "ch|Switzerland|Zurich, Geneva, Bern|47.3769|8.5417",
                "ua|Ukraine|Kyiv, Lviv, Odesa|50.4501|30.5234",
                "gb|United Kingdom|England, Scotland, Wales, N. Ireland|51.5074|-0.1278",
                "va|Vatican City|Vatican City|41.9029|12.4534"
            });
            AttachSubRegions(FindChild(europe, "eu_gb"), "gb", new string[] {
                "eng_lon|Greater London|London|51.5074|-0.1278",
                "eng_man|Greater Manchester|Manchester|53.4808|-2.2426",
                "eng_bir|West Midlands|Birmingham|52.4862|-1.8904",
                "scot|Scotland|Edinburgh, Glasgow|55.9533|-3.1883",
                "wales|Wales|Cardiff, Swansea|51.4816|-3.1791",
                "ni|Northern Ireland|Belfast|54.5973|-5.9301"
            });
            AttachSubRegions(FindChild(europe, "eu_de"), "de", new string[] {
                "bw|Baden-Wuerttemberg|Stuttgart|48.7758|9.1829",
                "by|Bavaria|Munich, Nuremberg|48.1351|11.5820",
                "be|Berlin|Berlin|52.5200|13.4050",
                "hh|Hamburg|Hamburg|53.5511|9.9937",
                "he|Hesse|Frankfurt|50.1109|8.6821",
                "nw|North Rhine-Westphalia|Cologne, Dusseldorf|50.9375|6.9603",
                "sn|Saxony|Dresden, Leipzig|51.0504|13.7373"
            });
            europe.Subtitle = europe.Children.Count + " countries";
            roots.Add(europe);

            // 3. NORTH AMERICA (23 countries — USA with all 50 states + DC, Canada with 13 provinces/territories)
            var na = MakeNode("c_na", "North America", "", 39.8283, -98.5795);
            AddCountries(na, "na", new string[]
            {
                "ag|Antigua and Barbuda|St. John's|17.1274|-61.8468",
                "bs|Bahamas|Nassau|25.0443|-77.3504",
                "bb|Barbados|Bridgetown|13.1132|-59.5988",
                "bz|Belize|Belmopan, Belize City|17.2510|-88.7590",
                "ca|Canada|13 provinces & territories|45.4215|-75.6972",
                "cr|Costa Rica|San Jose|9.9281|-84.0907",
                "cu|Cuba|Havana|23.1136|-82.3666",
                "dm|Dominica|Roseau|15.3092|-61.3794",
                "do|Dominican Republic|Santo Domingo|18.4861|-69.9312",
                "sv|El Salvador|San Salvador|13.6929|-89.2182",
                "gd|Grenada|St. George's|12.0561|-61.7488",
                "gt|Guatemala|Guatemala City|14.6349|-90.5069",
                "ht|Haiti|Port-au-Prince|18.5944|-72.3074",
                "hn|Honduras|Tegucigalpa|14.0723|-87.1921",
                "jm|Jamaica|Kingston, Montego Bay|17.9712|-76.7936",
                "mx|Mexico|Mexico City, Guadalajara, Monterrey|19.4326|-99.1332",
                "ni|Nicaragua|Managua|12.1150|-86.2362",
                "pa|Panama|Panama City|8.9824|-79.5199",
                "kn|Saint Kitts and Nevis|Basseterre|17.3026|-62.7177",
                "lc|Saint Lucia|Castries|14.0101|-60.9875",
                "vc|Saint Vincent and the Grenadines|Kingstown|13.1600|-61.2248",
                "tt|Trinidad and Tobago|Port of Spain|10.6549|-61.5019",
                "us|United States|All 50 states + DC|39.8283|-98.5795"
            });
            AttachSubRegions(FindChild(na, "na_us"), "us", new string[] {
                "al|Alabama|Birmingham, Montgomery|32.3182|-86.9023",
                "ak|Alaska|Anchorage, Juneau|64.2008|-149.4937",
                "az|Arizona|Phoenix, Tucson|34.0489|-111.0937",
                "ar|Arkansas|Little Rock|35.2010|-91.8318",
                "ca|California|Los Angeles, San Francisco, San Diego|36.7783|-119.4179",
                "co|Colorado|Denver, Boulder|39.5501|-105.7821",
                "ct|Connecticut|Hartford, New Haven|41.6032|-73.0877",
                "de|Delaware|Wilmington, Dover|38.9108|-75.5277",
                "dc|District of Columbia|Washington, D.C.|38.9072|-77.0369",
                "fl|Florida|Miami, Orlando, Tampa|27.6648|-81.5158",
                "ga|Georgia|Atlanta, Savannah|32.1656|-82.9001",
                "hi|Hawaii|Honolulu, Maui|19.8968|-155.5828",
                "id|Idaho|Boise|44.0682|-114.7420",
                "il|Illinois|Chicago, Springfield|40.6331|-89.3985",
                "in|Indiana|Indianapolis|40.2672|-86.1349",
                "ia|Iowa|Des Moines|41.8780|-93.0977",
                "ks|Kansas|Wichita, Topeka|39.0119|-98.4842",
                "ky|Kentucky|Louisville, Lexington|37.8393|-84.2700",
                "la|Louisiana|New Orleans, Baton Rouge|30.9843|-91.9623",
                "me|Maine|Portland, Augusta|45.2538|-69.4455",
                "md|Maryland|Baltimore, Annapolis|39.0458|-76.6413",
                "ma|Massachusetts|Boston, Cambridge|42.4072|-71.3824",
                "mi|Michigan|Detroit, Ann Arbor|44.3148|-85.6024",
                "mn|Minnesota|Minneapolis, St. Paul|46.7296|-94.6859",
                "ms|Mississippi|Jackson|32.3547|-89.3985",
                "mo|Missouri|Kansas City, St. Louis|37.9643|-91.8318",
                "mt|Montana|Billings, Helena|46.8797|-110.3626",
                "ne|Nebraska|Omaha, Lincoln|41.4925|-99.9018",
                "nv|Nevada|Las Vegas, Reno|38.8026|-116.4194",
                "nh|New Hampshire|Manchester, Concord|43.1939|-71.5724",
                "nj|New Jersey|Newark, Jersey City|40.0583|-74.4057",
                "nm|New Mexico|Albuquerque, Santa Fe|34.5199|-105.8701",
                "ny|New York|New York City, Buffalo, Albany|40.7128|-74.0060",
                "nc|North Carolina|Charlotte, Raleigh|35.7596|-79.0193",
                "nd|North Dakota|Fargo, Bismarck|47.5515|-101.0020",
                "oh|Ohio|Columbus, Cleveland, Cincinnati|40.4173|-82.9071",
                "ok|Oklahoma|Oklahoma City, Tulsa|35.0078|-97.0929",
                "or|Oregon|Portland, Salem|43.8041|-120.5542",
                "pa|Pennsylvania|Philadelphia, Pittsburgh|41.2033|-77.1945",
                "ri|Rhode Island|Providence|41.5801|-71.4774",
                "sc|South Carolina|Charleston, Columbia|33.8361|-81.1637",
                "sd|South Dakota|Sioux Falls, Rapid City|43.9695|-99.9018",
                "tn|Tennessee|Nashville, Memphis|35.5175|-86.5804",
                "tx|Texas|Houston, Dallas, Austin, San Antonio|31.9686|-99.9018",
                "ut|Utah|Salt Lake City|39.3210|-111.0937",
                "vt|Vermont|Burlington, Montpelier|44.5588|-72.5778",
                "va|Virginia|Richmond, Virginia Beach|37.4316|-78.6569",
                "wa|Washington|Seattle, Bellevue, Spokane|47.7511|-120.7401",
                "wv|West Virginia|Charleston|38.5976|-80.4549",
                "wi|Wisconsin|Milwaukee, Madison|43.7844|-88.7879",
                "wy|Wyoming|Cheyenne, Jackson|43.0760|-107.2903"
            });
            AttachSubRegions(FindChild(na, "na_ca"), "ca", new string[] {
                "ab|Alberta|Calgary, Edmonton|53.9333|-116.5765",
                "bc|British Columbia|Vancouver, Victoria|49.2827|-123.1207",
                "mb|Manitoba|Winnipeg|49.8951|-97.1384",
                "nb|New Brunswick|Fredericton, Moncton|46.5653|-66.4619",
                "nl|Newfoundland and Labrador|St. John's|47.5615|-52.7126",
                "ns|Nova Scotia|Halifax|44.6488|-63.5752",
                "on|Ontario|Toronto, Ottawa|43.6532|-79.3832",
                "pe|Prince Edward Island|Charlottetown|46.2382|-63.1311",
                "qc|Quebec|Montreal, Quebec City|45.5017|-73.5673",
                "sk|Saskatchewan|Saskatoon, Regina|52.1332|-106.6700",
                "nt|Northwest Territories|Yellowknife|62.4540|-114.3718",
                "nu|Nunavut|Iqaluit|63.7467|-68.5170",
                "yt|Yukon|Whitehorse|60.7212|-135.0568"
            });
            na.Subtitle = na.Children.Count + " countries";
            roots.Add(na);

            // 4. AFRICA (54 countries)
            var africa = MakeNode("c_africa", "Africa", "", 1.6508, 17.2896);
            AddCountries(africa, "af", new string[]
            {
                "dz|Algeria|Algiers, Oran|36.7538|3.0588",
                "ao|Angola|Luanda|-8.8390|13.2894",
                "bj|Benin|Porto-Novo, Cotonou|6.4969|2.6289",
                "bw|Botswana|Gaborone|-24.6282|25.9231",
                "bf|Burkina Faso|Ouagadougou|12.3714|-1.5197",
                "bi|Burundi|Gitega, Bujumbura|-3.3614|29.3599",
                "cv|Cabo Verde|Praia|14.9330|-23.5133",
                "cm|Cameroon|Yaounde, Douala|3.8480|11.5021",
                "cf|Central African Republic|Bangui|4.3947|18.5582",
                "td|Chad|N'Djamena|12.1348|15.0557",
                "km|Comoros|Moroni|-11.7172|43.2473",
                "cg|Congo (Republic)|Brazzaville|-4.2634|15.2429",
                "cd|DR Congo|Kinshasa, Lubumbashi|-4.4419|15.2663",
                "ci|Cote d'Ivoire|Abidjan, Yamoussoukro|5.3600|-4.0083",
                "dj|Djibouti|Djibouti City|11.8251|42.5903",
                "eg|Egypt|Cairo, Alexandria, Giza|30.0444|31.2357",
                "gq|Equatorial Guinea|Malabo|3.7504|8.7371",
                "er|Eritrea|Asmara|15.3229|38.9251",
                "sz|Eswatini|Mbabane|-26.3054|31.1367",
                "et|Ethiopia|Addis Ababa|9.0320|38.7469",
                "ga|Gabon|Libreville|0.4162|9.4673",
                "gm|Gambia|Banjul|13.4549|-16.5790",
                "gh|Ghana|Accra, Kumasi|5.6037|-0.1870",
                "gn|Guinea|Conakry|9.6412|-13.5784",
                "gw|Guinea-Bissau|Bissau|11.8817|-15.6178",
                "ke|Kenya|Nairobi, Mombasa|-1.2921|36.8219",
                "ls|Lesotho|Maseru|-29.3151|27.4869",
                "lr|Liberia|Monrovia|6.2907|-10.7605",
                "ly|Libya|Tripoli, Benghazi|32.8872|13.1913",
                "mg|Madagascar|Antananarivo|-18.8792|47.5079",
                "mw|Malawi|Lilongwe, Blantyre|-13.9626|33.7741",
                "ml|Mali|Bamako|12.6392|-8.0029",
                "mr|Mauritania|Nouakchott|18.0735|-15.9582",
                "mu|Mauritius|Port Louis|-20.1609|57.5012",
                "ma|Morocco|Casablanca, Rabat, Marrakech|33.5731|-7.5898",
                "mz|Mozambique|Maputo|-25.9692|32.5732",
                "na|Namibia|Windhoek|-22.5609|17.0658",
                "ne|Niger|Niamey|13.5116|2.1254",
                "ng|Nigeria|Lagos, Abuja, Kano|6.5244|3.3792",
                "rw|Rwanda|Kigali|-1.9403|29.8739",
                "st|Sao Tome and Principe|Sao Tome|0.3365|6.7273",
                "sn|Senegal|Dakar|14.7167|-17.4677",
                "sc|Seychelles|Victoria|-4.6191|55.4513",
                "sl|Sierra Leone|Freetown|8.4657|-13.2317",
                "so|Somalia|Mogadishu|2.0469|45.3182",
                "za|South Africa|Johannesburg, Cape Town, Durban|-26.2041|28.0473",
                "ss|South Sudan|Juba|4.8594|31.5713",
                "sd|Sudan|Khartoum|15.5007|32.5599",
                "tz|Tanzania|Dar es Salaam, Dodoma, Arusha|-6.7924|39.2083",
                "tg|Togo|Lome|6.1256|1.2254",
                "tn|Tunisia|Tunis|36.8065|10.1815",
                "ug|Uganda|Kampala|0.3476|32.5825",
                "zm|Zambia|Lusaka|-15.3875|28.3228",
                "zw|Zimbabwe|Harare|-17.8252|31.0335"
            });
            africa.Subtitle = africa.Children.Count + " countries";
            roots.Add(africa);

            // 5. SOUTH AMERICA (12 countries)
            var sa = MakeNode("c_sa", "South America", "", -14.2350, -51.9253);
            AddCountries(sa, "sa", new string[]
            {
                "ar|Argentina|Buenos Aires, Cordoba, Mendoza|-34.6037|-58.3816",
                "bo|Bolivia|La Paz, Santa Cruz|-16.4897|-68.1193",
                "br|Brazil|Sao Paulo, Rio de Janeiro, Brasilia|-23.5505|-46.6333",
                "cl|Chile|Santiago, Valparaiso|-33.4489|-70.6693",
                "co|Colombia|Bogota, Medellin, Cartagena|4.7110|-74.0721",
                "ec|Ecuador|Quito, Guayaquil|-0.1807|-78.4678",
                "gy|Guyana|Georgetown|6.8013|-58.1551",
                "py|Paraguay|Asuncion|-25.2637|-57.5759",
                "pe|Peru|Lima, Cusco|-12.0464|-77.0428",
                "sr|Suriname|Paramaribo|5.8520|-55.2038",
                "uy|Uruguay|Montevideo|-34.9011|-56.1645",
                "ve|Venezuela|Caracas|10.4806|-66.9036"
            });
            sa.Subtitle = sa.Children.Count + " countries";
            roots.Add(sa);

            // 6. OCEANIA (14 countries — Australia with all 8 states/territories)
            var oc = MakeNode("c_oceania", "Oceania", "", -25.2744, 133.7751);
            AddCountries(oc, "oc", new string[]
            {
                "au|Australia|8 states & territories|-25.2744|133.7751",
                "fj|Fiji|Suva, Nadi|-18.1248|178.4501",
                "ki|Kiribati|Tarawa|1.3382|173.0176",
                "mh|Marshall Islands|Majuro|7.1315|171.1845",
                "fm|Micronesia|Palikir|6.9248|158.1610",
                "nr|Nauru|Yaren|-0.5477|166.9209",
                "nz|New Zealand|Auckland, Wellington, Christchurch|-36.8485|174.7633",
                "pw|Palau|Ngerulmud|7.5004|134.6243",
                "pg|Papua New Guinea|Port Moresby|-9.4438|147.1803",
                "ws|Samoa|Apia|-13.8507|-171.7514",
                "sb|Solomon Islands|Honiara|-9.4456|159.9729",
                "to|Tonga|Nuku'alofa|-21.1393|-175.2049",
                "tv|Tuvalu|Funafuti|-8.5211|179.1962",
                "vu|Vanuatu|Port Vila|-17.7333|168.3273"
            });
            AttachSubRegions(FindChild(oc, "oc_au"), "au", new string[] {
                "nsw|New South Wales|Sydney, Newcastle|-33.8688|151.2093",
                "vic|Victoria|Melbourne, Geelong|-37.8136|144.9631",
                "qld|Queensland|Brisbane, Gold Coast|-27.4698|153.0251",
                "wa|Western Australia|Perth|-31.9505|115.8605",
                "sa|South Australia|Adelaide|-34.9285|138.6007",
                "tas|Tasmania|Hobart|-42.8821|147.3272",
                "act|Australian Capital Territory|Canberra|-35.2809|149.1300",
                "nt|Northern Territory|Darwin|-12.4634|130.8456"
            });
            oc.Subtitle = oc.Children.Count + " countries";
            roots.Add(oc);

            // 7. ANTARCTICA
            var ant = MakeNode("c_antarctica", "Antarctica", "Research stations & peninsula", -75.2510, -0.0714);
            AttachSubRegions(ant, "aq", new string[] {
                "mcmurdo|McMurdo Station|Ross Island|-77.8419|166.6863",
                "maitri|Maitri & Bharati (India)|Schirmacher Oasis & Larsemann Hills|-70.7667|11.7333",
                "peninsula|Antarctic Peninsula|Esperanza & Palmer|-64.7743|-64.0538"
            });
            roots.Add(ant);

            // Populate human-readable PathLabel for search results
            for (int i = 0; i < roots.Count; i++)
            {
                AssignPaths(roots[i], "");
            }

            _cachedRoots = roots;
            return _cachedRoots;
        }

        private static OfflineRegionNode BuildIndiaNode()
        {
            var india = MakeNode("as_in", "India", "28 states & 8 union territories (36)", 20.5937, 78.9629);

            // ALL 28 STATES + ALL 8 UNION TERRITORIES OF INDIA
            var statesSpec = new string[]
            {
                // Maharashtra FIRST for instant access, with ALL 36 districts below!
                "mh|Maharashtra|All 36 districts|19.7515|75.7139",
                "ap|Andhra Pradesh|Visakhapatnam, Vijayawada, Tirupati, Guntur|15.9129|79.7400",
                "ar|Arunachal Pradesh|Itanagar, Tawang, Pasighat|28.2180|94.7278",
                "as|Assam|Guwahati, Dibrugarh, Silchar, Jorhat|26.2006|92.9376",
                "br|Bihar|Patna, Gaya, Muzaffarpur, Bhagalpur|25.0961|85.3131",
                "cg|Chhattisgarh|Raipur, Bilaspur, Durg, Korba|21.2787|81.8661",
                "ga|Goa|North Goa, South Goa|15.2993|74.1240",
                "gj|Gujarat|Ahmedabad, Surat, Vadodara, Rajkot, Kutch|22.2587|71.1924",
                "hr|Haryana|Gurugram, Faridabad, Panipat, Ambala|29.0588|76.0856",
                "hp|Himachal Pradesh|Shimla, Manali, Dharamshala, Kullu|31.1048|77.1734",
                "jh|Jharkhand|Ranchi, Jamshedpur, Dhanbad, Bokaro|23.6102|85.2799",
                "ka|Karnataka|Bengaluru, Mysuru, Mangaluru, Hubballi-Dharwad|15.3173|75.7139",
                "kl|Kerala|Thiruvananthapuram, Kochi, Kozhikode, Thrissur|10.8505|76.2711",
                "mp|Madhya Pradesh|Indore, Bhopal, Burhanpur, Ujjain, Jabalpur, Gwalior|22.9734|78.6569",
                "mn|Manipur|Imphal, Churachandpur|24.6637|93.9063",
                "ml|Meghalaya|Shillong, Tura, Cherrapunji|25.4670|91.3662",
                "mz|Mizoram|Aizawl, Lunglei|23.1645|92.9376",
                "nl|Nagaland|Kohima, Dimapur|26.1584|94.5624",
                "od|Odisha|Bhubaneswar, Cuttack, Puri, Rourkela|20.9517|85.0985",
                "pb|Punjab|Amritsar, Ludhiana, Jalandhar, Patiala|31.1471|75.3412",
                "rj|Rajasthan|Jaipur, Jodhpur, Udaipur, Kota, Ajmer|27.0238|74.2179",
                "sk|Sikkim|Gangtok, Namchi|27.5330|88.5122",
                "tn|Tamil Nadu|Chennai, Coimbatore, Madurai, Tiruchirappalli|11.1271|78.6569",
                "ts|Telangana|Hyderabad, Warangal, Nizamabad, Karimnagar|18.1124|79.0193",
                "tr|Tripura|Agartala, Udaipur|23.9408|91.9882",
                "up|Uttar Pradesh|Lucknow, Varanasi, Agra, Noida, Kanpur, Prayagraj|26.8467|80.9462",
                "uk|Uttarakhand|Dehradun, Haridwar, Nainital, Rishikesh|30.0668|79.0193",
                "wb|West Bengal|Kolkata, Darjeeling, Siliguri, Howrah, Durgapur|22.9868|87.8550",
                // ALL 8 UNION TERRITORIES
                "an|Andaman and Nicobar Islands (UT)|Port Blair, Nicobar|11.7401|92.6586",
                "ch|Chandigarh (UT)|Chandigarh Tricity|30.7333|76.7794",
                "dn|Dadra and Nagar Haveli and Daman and Diu (UT)|Daman, Diu, Silvassa|20.3974|72.8328",
                "dl|Delhi (NCT / UT)|New Delhi, Central, South, North, East, West Delhi|28.6139|77.2090",
                "jk|Jammu and Kashmir (UT)|Srinagar, Jammu, Anantnag, Baramulla|33.7782|76.5762",
                "la|Ladakh (UT)|Leh, Kargil|34.1526|77.5771",
                "ld|Lakshadweep (UT)|Kavaratti, Agatti|10.5667|72.6417",
                "py|Puducherry (UT)|Puducherry, Karaikal, Mahe, Yanam|11.9416|79.8083"
            };
            AttachSubRegions(india, "in", statesSpec);

            // ALL 36 DISTRICTS OF MAHARASHTRA (100% Complete — Zero Missing!)
            AttachSubRegions(FindChild(india, "in_mh"), "in_mh", new string[] {
                "jalgaon|Jalgaon|Sakli, Yawal, Bhusawal, Chalisgaon, Pachora|21.0077|75.5626",
                "ahilyanagar|Ahilyanagar (Ahmednagar)|Shirdi, Sangamner, Shrirampur|19.0948|74.7480",
                "akola|Akola|Akola, Akot, Murtizapur, Balapur|20.7002|77.0082",
                "amravati|Amravati|Amravati, Achalpur, Chikhaldara|20.9320|77.7523",
                "beed|Beed|Beed, Parli, Ambajogai, Georai|18.9891|75.7601",
                "bhandara|Bhandara|Bhandara, Tumsar, Sakoli|21.1777|79.6570",
                "buldhana|Buldhana|Buldhana, Malkapur, Khamgaon, Shegaon|20.5293|76.1842",
                "chandrapur|Chandrapur|Chandrapur, Ballarpur, Tadoba|19.9615|79.2961",
                "chhatrapati_sambhajinagar|Chhatrapati Sambhajinagar (Aurangabad)|Ajanta, Ellora, Paithan|19.8762|75.3433",
                "dharashiv|Dharashiv (Osmanabad)|Tuljapur, Omerga, Kallam|18.1861|76.0419",
                "dhule|Dhule|Dhule, Shirpur, Sakri, Sindkheda|20.9042|74.7749",
                "gadchiroli|Gadchiroli|Gadchiroli, Aheri, Desaiganj|20.1809|80.0032",
                "gondia|Gondia|Gondia, Tirora, Deori|21.4624|80.2210",
                "hingoli|Hingoli|Hingoli, Basmath, Kalamnuri|19.7174|77.1494",
                "jalna|Jalna|Jalna, Partur, Ambad, Bhokardan|19.8347|75.8816",
                "kolhapur|Kolhapur|Kolhapur, Ichalkaranji, Panhala|16.7050|74.2433",
                "latur|Latur|Latur, Udgir, Ausa, Nilanga|18.4088|76.5604",
                "mumbai_city|Mumbai City|South Mumbai, Colaba, Dadar, CSMT|18.9388|72.8354",
                "mumbai_suburban|Mumbai Suburban|Bandra, Andheri, Borivali, Kurla|19.1136|72.8697",
                "nagpur|Nagpur|Nagpur, Kamptee, Ramtek, Hingna|21.1458|79.0882",
                "nanded|Nanded|Nanded, Degloor, Kinwat, Mukhed|19.1383|77.3210",
                "nandurbar|Nandurbar|Nandurbar, Shahada, Navapur, Taloda|21.3700|74.2400",
                "nashik|Nashik|Nashik, Malegaon, Trimbak, Igatpuri, Sinnar|19.9975|73.7898",
                "palghar|Palghar|Vasai-Virar, Boisar, Dahanu, Jawhar|19.6967|72.7699",
                "parbhani|Parbhani|Parbhani, Jintur, Sailu, Gangakhed|19.2608|76.7748",
                "pune|Pune|Pune City, Pimpri-Chinchwad, Baramati, Lonavala|18.5204|73.8567",
                "raigad|Raigad|Alibag, Panvel, Pen, Karjat, Mahad|18.5158|73.1822",
                "ratnagiri|Ratnagiri|Ratnagiri, Chiplun, Dapoli, Ganpatipule|16.9902|73.3120",
                "sangli|Sangli|Sangli, Miraj, Islampur, Vita|16.8524|74.5815",
                "satara|Satara|Satara, Karad, Mahabaleshwar, Wai|17.6805|74.0183",
                "sindhudurg|Sindhudurg|Malvan, Sawantwadi, Kankavli, Vengurla|16.1667|73.7000",
                "solapur|Solapur|Solapur, Pandharpur, Barshi, Akkalkot|17.6599|75.9064",
                "thane|Thane|Thane, Kalyan-Dombivli, Navi Mumbai, Bhiwandi|19.2183|72.9781",
                "wardha|Wardha|Wardha, Hinganghat, Sevagram, Arvi|20.7453|78.6022",
                "washim|Washim|Washim, Karanja, Risod, Mangrulpir|20.1119|77.1317",
                "yavatmal|Yavatmal|Yavatmal, Pusad, Wani, Digras|20.3888|78.1204"
            });

            // Major districts for neighbouring & major Indian states
            AttachSubRegions(FindChild(india, "in_gj"), "in_gj", new string[] {
                "ahmedabad|Ahmedabad|Ahmedabad, Sanand|23.0225|72.5714",
                "surat|Surat|Surat, Bardoli, Hazira|21.1702|72.8311",
                "vadodara|Vadodara|Vadodara, Dabhoi|22.3072|73.1812",
                "rajkot|Rajkot|Rajkot, Gondal|22.3039|70.8022",
                "kutch|Kutch|Bhuj, Gandhidham, Mandvi|23.2420|69.6669",
                "gandhinagar|Gandhinagar|Gandhinagar, Kalol|23.2156|72.6369",
                "bhavnagar|Bhavnagar|Bhavnagar, Palitana|21.7645|72.1519",
                "jamnagar|Jamnagar|Jamnagar, Dwarka|22.4707|70.0577",
                "valsad|Valsad|Vapi, Valsad, Umargam|20.5992|72.9342",
                "bharuch|Bharuch|Bharuch, Ankleshwar|21.7051|72.9959"
            });
            AttachSubRegions(FindChild(india, "in_mp"), "in_mp", new string[] {
                "burhanpur|Burhanpur|Burhanpur, Nepanagar, Shahpur|21.3100|76.2300",
                "khandwa|Khandwa|Khandwa, Omkareshwar|21.8314|76.3498",
                "khargone|Khargone|Khargone, Maheshwar|21.8231|75.6102",
                "indore|Indore|Indore, Mhow, Pithampur|22.7196|75.8577",
                "bhopal|Bhopal|Bhopal, Berasia|23.2599|77.4126",
                "ujjain|Ujjain|Ujjain, Nagda|23.1765|75.7885",
                "jabalpur|Jabalpur|Jabalpur, Bhedaghat|23.1815|79.9864",
                "gwalior|Gwalior|Gwalior, Dabra|26.2183|78.1828",
                "sagar|Sagar|Sagar, Bina|23.8388|78.7378",
                "rewa|Rewa|Rewa|24.5362|81.3037"
            });
            AttachSubRegions(FindChild(india, "in_ka"), "in_ka", new string[] {
                "bengaluru|Bengaluru Urban|Bengaluru City & Airport|12.9716|77.5946",
                "mysuru|Mysuru|Mysuru, Nanjangud|12.2958|76.6394",
                "belagavi|Belagavi|Belagavi, Gokak|15.8497|74.4977",
                "dakshina_kannada|Dakshina Kannada|Mangaluru, Puttur|12.9141|74.8560",
                "dharwad|Dharwad|Hubballi-Dharwad|15.4589|75.0078",
                "udupi|Udupi|Udupi, Manipal|13.3409|74.7421",
                "kalaburagi|Kalaburagi|Kalaburagi|17.3297|76.8343"
            });
            AttachSubRegions(FindChild(india, "in_dl"), "in_dl", new string[] {
                "new_delhi|New Delhi|Connaught Place, India Gate|28.6139|77.2090",
                "south_delhi|South Delhi|Saket, Hauz Khas|28.5245|77.2066",
                "north_delhi|North Delhi|Civil Lines, Rohini|28.7041|77.1025",
                "east_delhi|East Delhi|Mayur Vihar, Preet Vihar|28.6279|77.2940",
                "west_delhi|West Delhi|Dwarka, Janakpuri|28.6219|77.0878"
            });
            AttachSubRegions(FindChild(india, "in_ga"), "in_ga", new string[] {
                "north_goa|North Goa|Panaji, Mapusa, Calangute|15.4909|73.8278",
                "south_goa|South Goa|Margao, Vasco da Gama|15.2832|73.9862"
            });
            AttachSubRegions(FindChild(india, "in_up"), "in_up", new string[] {
                "lucknow|Lucknow|Lucknow Metro|26.8467|80.9462",
                "gbn|Gautam Buddha Nagar|Noida, Greater Noida|28.5355|77.3910",
                "agra|Agra|Agra, Fatehpur Sikri|27.1767|78.0081",
                "varanasi|Varanasi|Varanasi, Sarnath|25.3176|82.9739",
                "prayagraj|Prayagraj|Prayagraj|25.4358|81.8463",
                "kanpur|Kanpur Nagar|Kanpur|26.4499|80.3319",
                "ghaziabad|Ghaziabad|Ghaziabad, Indirapuram|28.6692|77.4538",
                "ayodhya|Ayodhya|Ayodhya, Faizabad|26.7922|82.1998"
            });
            AttachSubRegions(FindChild(india, "in_rj"), "in_rj", new string[] {
                "jaipur|Jaipur|Jaipur Metro|26.9124|75.7873",
                "udaipur|Udaipur|Udaipur|24.5854|73.7125",
                "jodhpur|Jodhpur|Jodhpur|26.2389|73.0243",
                "kota|Kota|Kota|25.2138|75.8648",
                "ajmer|Ajmer|Ajmer, Pushkar|26.4499|74.6399",
                "jaisalmer|Jaisalmer|Jaisalmer|26.9157|70.9083"
            });
            AttachSubRegions(FindChild(india, "in_tn"), "in_tn", new string[] {
                "chennai|Chennai|Chennai Metro|13.0827|80.2707",
                "coimbatore|Coimbatore|Coimbatore|11.0168|76.9558",
                "madurai|Madurai|Madurai|9.9252|78.1198",
                "trichy|Tiruchirappalli|Trichy|10.7905|78.7047",
                "salem|Salem|Salem|11.6643|78.1460",
                "kanyakumari|Kanniyakumari|Nagercoil, Kanyakumari|8.0883|77.5385"
            });
            AttachSubRegions(FindChild(india, "in_ts"), "in_ts", new string[] {
                "hyderabad|Hyderabad|Hyderabad, Secunderabad|17.3850|78.4867",
                "warangal|Warangal|Warangal, Hanamkonda|17.9689|79.5941",
                "nizamabad|Nizamabad|Nizamabad|18.6725|78.0941",
                "karimnagar|Karimnagar|Karimnagar|18.4386|79.1288"
            });
            AttachSubRegions(FindChild(india, "in_kl"), "in_kl", new string[] {
                "ernakulam|Ernakulam|Kochi, Aluva|9.9312|76.2673",
                "tvm|Thiruvananthapuram|Trivandrum, Kovalam|8.5241|76.9366",
                "kozhikode|Kozhikode|Calicut|11.2588|75.7804",
                "thrissur|Thrissur|Thrissur|10.5276|76.2144",
                "idukki|Idukki|Munnar, Thekkady|9.8498|76.9720"
            });
            AttachSubRegions(FindChild(india, "in_wb"), "in_wb", new string[] {
                "kolkata|Kolkata|Kolkata Metro|22.5726|88.3639",
                "darjeeling|Darjeeling|Darjeeling, Siliguri|27.0410|88.2663",
                "howrah|Howrah|Howrah|22.5958|88.2636",
                "paschim_bardhaman|Paschim Bardhaman|Durgapur, Asansol|23.5204|87.3119"
            });

            return india;
        }

        public static List<OfflineRegionNode> SearchAllNodes(string query, int maxResults = 40)
        {
            var results = new List<OfflineRegionNode>();
            if (string.IsNullOrWhiteSpace(query)) return results;
            string q = query.Trim().ToLowerInvariant();
            var roots = GetWorldHierarchy();
            for (int i = 0; i < roots.Count; i++)
            {
                CollectMatches(roots[i], q, results, maxResults);
                if (results.Count >= maxResults) break;
            }
            // Prefer exact-prefix matches first
            results.Sort((a, b) =>
            {
                bool aStarts = a.Name.ToLowerInvariant().StartsWith(q);
                bool bStarts = b.Name.ToLowerInvariant().StartsWith(q);
                if (aStarts != bStarts) return aStarts ? -1 : 1;
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
            return results;
        }

        private static void CollectMatches(OfflineRegionNode node, string q, List<OfflineRegionNode> results, int maxResults)
        {
            if (node == null || results.Count >= maxResults) return;
            bool match = (node.Name != null && node.Name.ToLowerInvariant().Contains(q))
                      || (node.Subtitle != null && node.Subtitle.ToLowerInvariant().Contains(q));
            if (match)
            {
                results.Add(node);
                if (results.Count >= maxResults) return;
            }
            for (int i = 0; i < node.Children.Count; i++)
            {
                CollectMatches(node.Children[i], q, results, maxResults);
                if (results.Count >= maxResults) return;
            }
        }

        private static void AssignPaths(OfflineRegionNode node, string parentPath)
        {
            node.PathLabel = string.IsNullOrEmpty(parentPath) ? node.Name : (parentPath + " > " + node.Name);
            for (int i = 0; i < node.Children.Count; i++)
            {
                AssignPaths(node.Children[i], node.PathLabel);
            }
        }

        private static OfflineRegionNode MakeNode(string id, string name, string subtitle, double lat, double lon)
        {
            return new OfflineRegionNode { Id = id, Name = name, Subtitle = subtitle, Lat = lat, Lon = lon };
        }

        private static void AddCountries(OfflineRegionNode continent, string prefix, string[] rows)
        {
            for (int i = 0; i < rows.Length; i++)
            {
                var p = rows[i].Split('|');
                if (p.Length < 5) continue;
                double lat, lon;
                if (!double.TryParse(p[3].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out lat)) continue;
                if (!double.TryParse(p[4].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out lon)) continue;
                continent.Children.Add(new OfflineRegionNode
                {
                    Id = prefix + "_" + p[0].Trim(),
                    Name = p[1].Trim(),
                    Subtitle = p[2].Trim(),
                    Lat = lat,
                    Lon = lon
                });
            }
        }

        private static void AttachSubRegions(OfflineRegionNode parent, string prefix, string[] rows)
        {
            if (parent == null) return;
            for (int i = 0; i < rows.Length; i++)
            {
                var p = rows[i].Split('|');
                if (p.Length < 5) continue;
                double lat, lon;
                if (!double.TryParse(p[3].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out lat)) continue;
                if (!double.TryParse(p[4].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out lon)) continue;
                parent.Children.Add(new OfflineRegionNode
                {
                    Id = prefix + "_" + p[0].Trim(),
                    Name = p[1].Trim(),
                    Subtitle = p[2].Trim(),
                    Lat = lat,
                    Lon = lon
                });
            }
            if (parent.Children.Count > 0 && string.IsNullOrEmpty(parent.Subtitle))
            {
                parent.Subtitle = parent.Children.Count + " regions";
            }
        }

        private static OfflineRegionNode FindChild(OfflineRegionNode parent, string id)
        {
            if (parent == null) return null;
            for (int i = 0; i < parent.Children.Count; i++)
            {
                if (parent.Children[i].Id == id) return parent.Children[i];
            }
            return null;
        }

        private static void SortChildrenAlphaKeepFirst(OfflineRegionNode parent, string pinnedId)
        {
            parent.Children.Sort((a, b) =>
            {
                if (a.Id == pinnedId) return -1;
                if (b.Id == pinnedId) return 1;
                return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
        }
    }
}

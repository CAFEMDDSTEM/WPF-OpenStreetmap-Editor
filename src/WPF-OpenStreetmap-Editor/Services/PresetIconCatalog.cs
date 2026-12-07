namespace WPF_OpenStreetmap_Editor.Services;

public static class PresetIconCatalog {
    public static string? Resolve(string? icon, string? name) {
        var hint = $"{icon} {name}".ToLowerInvariant().Replace('_', ' ').Replace('-', ' ');

        if (ContainsAny(hint, "ferry", "ship", "boat", "harbour", "harbor", "boatyard", "maritime")) return "Ship";
        if (ContainsAny(hint, "soccer", "football", "basketball", "tennis", "volleyball", "sport", "sports", "stadium", "pitch")) return "Trophy";
        if (ContainsAny(hint, "wind turbine", "windmill", "windpump")) return "Wind";
        if (ContainsAny(hint, "lighthouse")) return "Lamp";
        if (ContainsAny(hint, "water tower")) return "TowerControl";
        if (ContainsAny(hint, "man made", "factory", "works", "industrial", "chimney", "crane", "silo", "kiln")) return "Factory";
        if (ContainsAny(hint, "power", "electricity", "generator", "transformer")) return "Zap";
        if (ContainsAny(hint, "emergency", "fire station", "ambulance", "hydrant")) return "Siren";
        if (ContainsAny(hint, "medical", "hospital", "clinic", "doctor", "dentist", "pharmacy")) return "HeartPulse";
        if (ContainsAny(hint, "recycling", "waste", "rubbish", "sanitary dump")) return "Recycle";
        if (ContainsAny(hint, "drinking water", "fountain", "spring")) return "Droplets";
        if (ContainsAny(hint, "information", "tourist info", "guidepost")) return "Info";
        if (ContainsAny(hint, "viewpoint", "lookout")) return "Binoculars";
        if (ContainsAny(hint, "camp site", "camp pitch", "tent", "shelter")) return "TentTree";
        if (ContainsAny(hint, "bench", "picnic table")) return "Armchair";
        if (ContainsAny(hint, "playground", "leisure", "recreation", "attraction", "golf", "climbing")) return "Play";
        if (ContainsAny(hint, "motorway", "trunk", "primary", "secondary", "tertiary", "unclassified", "highway", "road", "street")) return "Route";
        if (ContainsAny(hint, "cycleway", "bicycle", "bike")) return "Bike";
        if (ContainsAny(hint, "footway", "footpath", "path", "steps", "pedestrian", "bridleway", "trail", "hiking")) return "Footprints";
        if (ContainsAny(hint, "building", "house", "residential", "apartment")) return "Building2";
        if (ContainsAny(hint, "addr", "address", "postal", "housenumber")) return "Mail";
        if (ContainsAny(hint, "place", "village", "town", "city", "locality", "hamlet", "suburb")) return "MapPin";
        if (ContainsAny(hint, "water", "river", "lake", "stream", "harbour", "wetland", "dam", "canal")) return "Waves";
        if (ContainsAny(hint, "forest", "wood", "tree", "natural", "park", "garden", "grass")) return "TreePine";
        if (ContainsAny(hint, "shop", "store", "supermarket", "market", "mall")) return "ShoppingBag";
        if (ContainsAny(hint, "restaurant", "cafe", "food", "fast food", "bar", "pub", "bakery")) return "Utensils";
        if (ContainsAny(hint, "school", "kindergarten", "university", "college", "library")) return "GraduationCap";
        if (ContainsAny(hint, "parking", "garage")) return "SquareParking";
        if (ContainsAny(hint, "railway", "station", "train", "tram", "subway", "aerialway")) return "TrainFront";
        if (ContainsAny(hint, "bus", "taxi", "ferry", "transport", "platform")) return "BusFront";
        if (ContainsAny(hint, "religion", "church", "mosque", "temple", "worship", "cemetery")) return "Church";
        if (ContainsAny(hint, "office", "administration", "government")) return "Building";
        if (ContainsAny(hint, "craft", "workshop", "carpenter", "blacksmith")) return "Hammer";
        if (ContainsAny(hint, "landuse", "land use", "field", "farm", "meadow", "orchard")) return "Sprout";
        if (ContainsAny(hint, "amenity", "facility")) return "CircleDot";
        return name is not null && name.Length > 0 ? "Tags" : null;
    }

    private static bool ContainsAny(string hint, params string[] keywords) {
        return keywords.Any(keyword => ContainsWordOrPhrase(hint, keyword));
    }

    private static bool ContainsWordOrPhrase(string text, string value) {
        var searchStart = 0;
        while (searchStart < text.Length) {
            var index = text.IndexOf(value, searchStart, StringComparison.Ordinal);
            if (index < 0) return false;

            var end = index + value.Length;
            var startsAtBoundary = index == 0 || !char.IsLetterOrDigit(text[index - 1]);
            var endsAtBoundary = end == text.Length || !char.IsLetterOrDigit(text[end]);
            if (startsAtBoundary && endsAtBoundary) return true;
            searchStart = index + 1;
        }

        return false;
    }
}

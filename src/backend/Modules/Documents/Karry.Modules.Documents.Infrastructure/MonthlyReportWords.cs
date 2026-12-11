namespace Karry.Modules.Documents.Infrastructure;

/// <summary>The monthly report's words, in French and English: a figure's label by its code, and the method's sentences.</summary>
internal static class MonthlyReportWords
{
    private static readonly Dictionary<string, (string Fr, string En)> Texts = new(StringComparer.Ordinal)
    {
        ["title"] = ("Rapport mensuel", "Monthly report"),
        ["found"] = ("Constats et corrections", "Findings and corrections"),
        ["fuel"] = ("Carburant", "Fuel"),
        ["machines"] = ("Détail par engin", "Machine by machine"),
        ["method"] = ("Méthode et hypothèses", "Method and assumptions"),
        ["machine"] = ("Engin", "Machine"),
        ["hours"] = ("h", "h"),
        ["km"] = ("km", "km"),
        ["content_hash"] = ("Empreinte du contenu", "Content hash"),
        ["check"] = ("Vérifier ce document", "Check this document"),

        ["integrity.flags_opened"] = ("Alertes ouvertes", "Flags raised"),
        ["integrity.flags_resolved_by_case"] = ("Alertes résolues par un dossier", "Flags resolved by a case"),
        ["integrity.flags_cleared"] = ("Alertes levées au réexamen", "Flags cleared when judged again"),
        ["integrity.cases_resolved"] = ("Dossiers clos", "Cases resolved"),
        ["weighbridge.ticket_reversals"] = ("Tickets de pesée annulés", "Weighbridge tickets reversed"),
        ["trust.signed_records"] = ("Enregistrements signés (formulaires papier évités)", "Records signed (paper forms replaced)"),
        ["verification.entries_decided"] = ("Saisies vérifiées", "Entries reviewed"),
        ["verification.entries_waiting"] = ("Saisies en attente en fin de mois", "Entries waiting at month end"),
        ["verification.decision_hours_median"] = ("Délai de vérification médian (h)", "Median hours to review"),
        ["verification.decision_hours_p90"] = ("Délai de vérification, 9 sur 10 (h)", "Hours to review, 9 in 10"),
        ["fuel.saved_litres"] = ("Carburant économisé, estimation (L)", "Fuel saved, estimated (L)"),
        ["fuel.saved_value"] = ("Valeur estimée", "Estimated value"),
        ["fuel.price_per_litre"] = ("Prix du litre retenu", "Price per litre used"),
        ["fuel.price_month"] = ("Mois du prix", "Month of the price"),
        ["fuel.machines_compared"] = ("Engins comparés", "Machines compared"),
        ["fuel.machines_without_baseline"] = ("Engins sans référence", "Machines without a baseline"),
        ["fuel.machine.baseline_months"] = ("Mois de référence", "Baseline months"),
        ["fuel.machine.baseline_litres"] = ("Litres de référence", "Baseline litres"),
        ["fuel.machine.baseline_use"] = ("Usage de référence", "Baseline use"),
        ["fuel.machine.baseline_intervals"] = ("Intervalles de référence", "Baseline intervals"),
        ["fuel.machine.month_litres"] = ("Litres du mois", "Month's litres"),
        ["fuel.machine.month_use"] = ("Usage du mois", "Month's use"),
        ["fuel.machine.saved_litres"] = ("Litres économisés", "Litres saved"),

        ["method.period"] = (
            "Le mois va de minuit le 1er à minuit le 1er suivant, à l'heure de l'entreprise. Un enregistrement compte dans le mois où le serveur l'a reçu.",
            "The month runs from midnight on its 1st to midnight on the next, on the company's clock. A record counts in the month the server received it."),
        ["method.fuel_saved"] = (
            "Économie estimée : pour chaque engin, litres par heure (ou km) de ses trois premiers mois mesurés, appliqués à l'usage du mois, moins les litres du mois. Les estimations (compteur en panne) sont exclues. Un chiffre négatif : l'engin a consommé davantage. La cause d'un écart n'est pas établie.",
            "Estimated saving: for each machine, the litres per hour (or km) of its first three measured months, applied to the month's use, less the month's litres. Estimates (a failed meter) are left out. A negative figure means it burnt more. The cause of a difference is not established."),
        ["method.fuel_value"] = (
            "Valeur : litres économisés multipliés par le prix du litre saisi par l'entreprise pour ce mois ou le plus récent avant lui.",
            "Value: the litres saved times the price per litre the company entered for this month, or the latest before it."),
        ["method.fuel_no_price"] = ("Aucun prix du litre n'a été saisi : aucune valeur n'est avancée.", "No price per litre was entered: no value is claimed."),
        ["method.fuel_no_baseline"] = (
            "Les engins sans trois mois de référence et au moins 8 intervalles ne sont pas comparés.",
            "Machines without three baseline months and at least 8 intervals are not compared."),
    };

    /// <summary>The words for a code; the code itself for one this list does not know.</summary>
    public static string Of(string code, bool english) => Texts.TryGetValue(code, out var text) ? (english ? text.En : text.Fr) : code;
}

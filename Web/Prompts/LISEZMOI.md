# Les prompts de Narratum

Tout ce que Narratum envoie à un modèle est écrit ici, en fichiers [Prompty](https://github.com/microsoft/prompty) : un en-tête YAML (nom, description, entrées), puis le texte, avec des variables `{{ … }}` et des conditions `{% if … %}` (sous-ensemble de Jinja). Le code C# ne fait que préparer les données.

| Dossier | Contenu |
|---|---|
| `narrateur/` | `page.prompty`, le prompt complet du narrateur (système, puis message), et ses morceaux : mémoire, personnages en scène, fils cachés, notes cachées |
| `analyste/` | le message système des analystes, leur contexte commun, l'enveloppe de leurs messages et la consigne de chaque agent |
| `memoire/` | les résumés de page isolée, de chapitre et global |
| `commun/` | ce que partagent le narrateur et les analystes : bible, point de vue, scène, résumés, consigne de langue |

## Deux sortes de fichiers

- **Un fragment** n'a pas de marqueur de rôle : son texte est rendu tel quel, sans le dernier saut de ligne du fichier (`PromptTemplates.Text`).
- **Un prompt complet** a des marqueurs `system:` et `user:` (`PromptTemplates.Messages`). Seul `narrateur/page.prompty` est de cette sorte pour l'instant.

## Les réglages d'un analyste

Chaque consigne d'analyste (`analyste/*.prompty`) déclare sa température et son plafond de tokens dans son en-tête :

```yaml
model:
  options:
    temperature: 0.2
    maxOutputTokens: 400
```

Ils remplacent ceux du profil du modèle, pensés pour la page du narrateur. Le plafond est ramené à ce que le contexte laisse une fois le prompt envoyé. Les résumés de la mémoire gardent pour l'instant les réglages du profil.

## Règles à garder

- **Fins de ligne LF.** Prompty garde celles du fichier ; `.gitattributes` les fixe, et un fichier en CRLF est refusé au chargement.
- **Les espaces comptent.** Un `{% if %}` placé en début ou en fin de ligne décide d'un saut de ligne.
- **La logique reste en C#.** Les noms nettoyés, les valeurs par défaut des personnes, les listes filtrées arrivent prêts ; le gabarit ne fait que des `if` et des `for`.
- **Pas d'inclusion entre fichiers** (le sous-ensemble Jinja n'en a pas) : un morceau partagé est rendu par le C#, puis passé en entrée.

## Changer un prompt

1. Modifier le fichier.
2. Lancer les tests : le banc d'essai (`Web.Tests/Bench`) compare chaque prompt des dix pages du scénario Delorme à sa référence, et échoue au moindre écart.
3. Si le changement est voulu, réapprouver les références avec la variable `NARRATUM_BENCH_APPROVE=1`, puis relire leur diff comme du code.

# Coût en tokens d'une histoire Narratum, et ce qu'il coûterait chez un fournisseur cloud

*Relevé du 30/11/2026, à partir des traces enregistrées dans `Web/narratum.db` (lecture seule).*

## En bref

- **Une page coûte entre 12 000 et 30 000 tokens en entrée, et 2 000 à 3 000 en sortie.** L'entrée pèse donc environ dix fois plus que la sortie. Une page fait appel à huit agents : le narrateur, puis sept analystes qui relisent chacun le contexte.
- **Le chiffre de référence est l'histoire « Julie »**, ta partie du 29/11 sur le code actuel : **≈ 30 000 tokens en entrée et 2 900 en sortie par page**.
- **Pour 100 pages au rythme de « Julie »** :

  | Modèle | Coût |
  |---|---|
  | Cydonia 24B chez OpenRouter | ≈ 1 $ |
  | Modèle « médian » du marché | ≈ 3 $ |
  | Modèle haut de gamme | ≈ 13 $ |
  | Modèle de frontière | ≈ 45 $ |

- **Le narrateur ne représente qu'environ 20 % de l'entrée.** Un réglage hybride serait donc bien plus économique : un bon modèle cloud pour le narrateur, et un modèle bon marché (ou ton Cydonia local) pour les analystes. Voir plus bas.

## 1. Ce qui a été mesuré

Pour chaque appel, chaque page enregistre ses traces (`SerializedPipelineResult`), avec les `PromptTokens` et `CompletionTokens` renvoyés par LM Studio. Quand un agent recommence après un JSON illisible, ses deux appels sont additionnés : les relances sont donc comptées.

Les pages sans compteurs ne sont pas prises en compte : les premières histoires sur Azure ou phi-4-mini, et les pages 0 (prologue, qui ne fait pas appel au modèle).

| Histoire | Pages | Entrée totale | Sortie totale | Entrée / page | Sortie / page | Texte / page |
|---|---:|---:|---:|---:|---:|---:|
| **Julie (partie 1)** — ta partie, code actuel | 13 | 391 979 | 37 374 | **30 152** | **2 875** | 3 600 car. |
| La Remplaçante (partie 1) — ta partie | 5 | 129 700 | 15 412 | 25 940 | 3 082 | 2 340 car. |
| Session longue (Tour) — avant les fiches et la cohérence actuelle | 21 | 305 842 | 43 750 | 14 564 | 2 083 | 2 360 car. |
| Test IQ3_XXS (Tour, petit univers) | 4 | 49 477 | 11 434 | 12 369 | 2 858 | 2 140 car. |

L'écart entre les histoires vient surtout de la taille de l'univers : nombre de personnages, longueur des fiches, prologue. L'univers « Julie » est riche, avec un prologue de 4 280 caractères. Celui de la Tour est minimal.

### Le poids d'une page au fil de l'histoire (« Julie »)

| Page | 1 | 2 | 3 | 4 | 5 | 6 | 7 | 8 | 9 | 10 | 11 | 12 | 13 |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| Entrée | 34,7k | 24,5k | 26,8k | 33,6k | 24,7k | 24,6k | 25,3k | **53,7k** | 25,4k | 32,5k | 31,3k | 29,5k | 25,3k |
| Sortie | 5,8k | 2,5k | 2,6k | 3,2k | 1,9k | 2,1k | 1,8k | **5,8k** | 2,2k | 3,3k | 2,4k | 1,9k | 1,8k |

- **La page 1 est plus chère** : il faut remplir toutes les fiches et rattraper le résumé du prologue.
- **La page 8 est la plus chère.** Elle clôt le chapitre 1 (résumé de chapitre et résumé global). En plus, l'agent Personnages a dû recommencer (21 000 tokens d'entrée à lui seul).
- **Le reste du temps, le coût d'une page est stable (25 000 à 33 000 tokens).** Il ne grossit pas avec la longueur de l'histoire, parce que la mémoire résume au lieu de tout renvoyer. La session longue de 21 pages le confirme.

## 2. Qui consomme quoi (« Julie », 13 pages)

| Agent | Entrée | Part | Sortie | Part |
|---|---:|---:|---:|---:|
| Personnages | 105 243 | 27 % | 15 678 | 42 % |
| **Narrateur** | 69 076 | **18 %** | 12 414 | **33 %** |
| Cohérence | 68 284 | 17 % | 310 | 1 % |
| Choix | 53 811 | 14 % | 2 701 | 7 % |
| Résumé de page | 52 745 | 13 % | 1 529 | 4 % |
| Secrets (repli quand le narrateur n'a pas écrit de notes) | 17 654 | 5 % | 1 254 | 3 % |
| Fiches (remplissage des valeurs manquantes) | 16 455 | 4 % | 2 807 | 8 % |
| Mémoire (rattrapage, chapitres, résumé global) | 8 711 | 2 % | 681 | 2 % |

- **Les analystes représentent plus de 80 % de l'entrée.** Ils reçoivent tous le même contexte de page, chacun avec sa propre consigne à la fin.
- **L'agent Personnages est le plus gros poste**, en entrée comme en sortie. Il reçoit le registre complet et renvoie un JSON détaillé. C'est aussi lui qui recommence le plus souvent.

## 3. Coût estimé

### Les gammes de prix retenues

Les prix sont en dollars par million de tokens (entrée / sortie). Ils sont indicatifs et à vérifier au moment du choix : les comparateurs ne sont pas toujours d'accord entre eux.

| Gamme | Entrée | Sortie | Repère |
|---|---:|---:|---|
| **Cydonia 24B chez OpenRouter** | 0,30 | 0,50 | La famille de ton modèle actuel (v4.1 hébergée), lecture du cache à 0,15 |
| Économique | 0,10 | 0,40 | Les petits modèles « flash / nano / lite » |
| Médian du marché | 0,75 | 3,00 | Médiane relevée sur les modèles suivis par un comparateur |
| Haut de gamme | 3,00 | 15,00 | Les grands modèles généralistes |
| Frontière | 10,00 | 50,00 | Les modèles les plus puissants |

### Coût par page et pour 100 pages, sans cache

| Gamme | Julie / page | Julie, 13 pages | **Julie, 100 pages** | Tour (petit univers), 100 pages |
|---|---:|---:|---:|---:|
| Cydonia 24B (OpenRouter) | 0,010 $ | 0,14 $ | **1,05 $** | 0,54 $ |
| Économique | 0,004 $ | 0,05 $ | **0,42 $** | 0,23 $ |
| Médian du marché | 0,031 $ | 0,41 $ | **3,12 $** | 1,72 $ |
| Haut de gamme | 0,134 $ | 1,74 $ | **13,36 $** | 7,49 $ |
| Frontière | 0,445 $ | 5,79 $ | **44,53 $** | 24,98 $ |

### Avec le cache de prompt

Les analystes d'une même page commencent tous par le même contexte. Chez les fournisseurs qui facturent moins cher l'entrée déjà vue, environ **47 % de l'entrée de « Julie »** pourrait être lue depuis le cache. Ce chiffre suppose une remise de 75 % sur les tokens en cache, ou le prix affiché de 0,15 $ pour Cydonia.

| Gamme | Julie, 100 pages, avec cache |
|---|---:|
| Cydonia 24B (OpenRouter) | 0,84 $ |
| Économique | 0,31 $ |
| Médian du marché | 2,33 $ |
| Haut de gamme | 10,18 $ |
| Frontière | 33,92 $ |

Le cache réduit la facture de 20 à 25 %. Le gain reste limité, parce que la sortie, qui n'est jamais en cache, pèse lourd sur les modèles chers.

### Le réglage hybride

Narratum sait déjà utiliser un modèle pour l'écrivain et un autre pour l'analyste. Voici ce que donnerait « Julie » avec le narrateur sur un modèle haut de gamme (3 / 15) et les analystes sur Cydonia (0,30 / 0,50) :

| Réglage | Par page | 100 pages |
|---|---:|---:|
| Tout en haut de gamme | 0,134 $ | 13,36 $ |
| **Narrateur haut de gamme + analystes Cydonia** | **0,039 $** | **3,86 $** |
| Narrateur haut de gamme + analystes en local (LM Studio) | 0,030 $ | 3,02 $ |

Le texte écrit, c'est-à-dire la partie que tu lis, viendrait du modèle cher. Le reste du travail coûterait trois à quatre fois moins.

## 4. Ce qui ferait varier ces chiffres

- **Le tokeniseur.** Les comptes viennent de celui de Cydonia (Mistral). En français, un autre modèle peut compter 10 à 25 % de tokens en plus ou en moins pour le même texte.
- **La fenêtre de contexte.** En local, le narrateur est limité à environ 5 900 tokens de contexte : Cydonia est chargé avec 8 192. Sur Julie, il frôlait déjà cette limite (93 à 99 % à partir de la page 5), et deux résumés de page ont été écartés faute de place à la page 12. Un modèle cloud est pris avec 128 000 tokens de contexte (`CloudContext`). Rien ne serait écarté, et le narrateur aurait quelques centaines de tokens de plus.
- **Le réglage « pages intégrales ».** Il est réglé à 1 aujourd'hui. Le passer à 3 ajouterait environ 2 pages complètes au prompt du narrateur seul, soit à peu près 2 000 tokens par page (+7 % sur l'entrée).
- **Les relances.** Avec Cydonia, une partie des JSON est illisible et l'agent recommence : c'est le cas des pages 1 et 8 de Julie. Un modèle cloud qui produit nativement du JSON structuré relancerait moins, ce qui ferait baisser l'entrée de quelques pourcents.
- **Les modèles qui « réfléchissent ».** Leurs tokens de raisonnement sont facturés comme de la sortie. Cela peut multiplier la sortie par 2 à 5, et donc nettement renchérir les gammes chères.
- **Les images.** Elles ne sont pas comptées ici : leur génération est facturée à part, à l'image.
- **La modération.** Les grands fournisseurs appliquent des filtres de contenu. Selon le contenu des histoires, certains appels peuvent être refusés, et un refus coûte quand même l'entrée envoyée. Les modèles d'OpenRouter orientés fiction, comme Cydonia, sont plus permissifs.

## 5. Pour rejouer le calcul

Le script `tokens.py` lit la base en lecture seule (`mode=ro`), additionne `PromptTokens` et `CompletionTokens` par agent et par page, et estime la part de l'entrée qui peut être mise en cache. Il est resté dans le dossier temporaire de la session, mais peut être ajouté à `Docs/` si tu veux le garder.

Le cache est estimé ainsi : pour chaque page, le contexte commun aux analystes vaut à peu près le plus petit de leurs prompts, moins 150 tokens de consigne. Il est compté une fois pour chacun des analystes suivants.

## Sources des prix

- Cydonia 24B v4.1 chez OpenRouter : [openrouter.ai](https://openrouter.ai/thedrummer/cydonia-24b-v4.1), [pricepertoken.com](https://pricepertoken.com/pricing-page/model/thedrummer-cydonia-24b-v4.1), [llmprice.com](https://llmprice.com/models/openrouter-thedrummer-cydonia-24b-v4-1/)
- Gammes du marché, novembre 2026 : [benchlm.ai — LLM pricing statistics](https://benchlm.ai/stats/llm-pricing), [morphllm.com](https://www.morphllm.com/llm-api), [getnadir.com](https://getnadir.com/blog/llm-api-pricing-june-2026-complete-comparison/), [aiganak.com](https://aiganak.com/llm-api-pricing/)

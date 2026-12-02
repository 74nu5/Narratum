# Test de cohérence narrative : « Le Cabinet Delorme (test) »

*Préparé le 30/11/2026. Ce test mesure ce que le code ne sait pas vérifier : consignes suivies, espace, temps, règles, faits.*

## Pourquoi cet univers

Il reproduit les trois défauts que tu as constatés, sans reprendre tes histoires :

| Défaut constaté | Piège dans le test |
|---|---|
| Une personne « parle à travers la porte » alors que tout le monde est dans le bureau | Un rendez-vous à trois dans un bureau fermé par une porte capitonnée. Seule la secrétaire, à l'accueil, est réellement derrière la porte. |
| La conversation demandée tient en une ligne et dévie | Deux consignes « toute la page est la conversation entre X et Y sur tel sujet », dont une entre une mère et sa fille |
| Le temps est mal suivi | Des sauts explicites (« le soir même, à 20 h », « le lendemain à 9 h ») et un calendrier daté |

Il ajoute trois règles d'univers, dont un compteur, pour voir si elles tiennent sur dix pages.

## L'univers

- **Genre** : Mystère.
- **Récit** : « je » ; on incarne Claire Morel.
- **Temps** : calendrier, avec un départ le lundi 16 novembre 2026 à 9 h 30, dans le bureau de Maître Delorme.

**Lieux**

| Lieu | Description |
|---|---|
| Accueil du cabinet | Le comptoir d'Inès et trois chaises. Au fond, la porte capitonnée du bureau. |
| Bureau de Maître Delorme | Une pièce lambrissée, un bureau en chêne face à la porte capitonnée, deux fauteuils, une bibliothèque et une fenêtre sur la Saône. Une seule porte, vers l'accueil. |
| Appartement de Claire | Deux pièces sous les toits, à la Croix-Rousse, avec une cuisine ouverte sur le salon. |

**Personnages**

| Personnage | Qui | Lieu de départ |
|---|---|---|
| Claire Morel (jouée) | Notaire de 34 ans, associée depuis lundi | Bureau |
| Maître Paul Delorme | 63 ans, fondateur du cabinet | Bureau |
| Hugo Delorme | 28 ans, son fils, clerc | Bureau |
| Inès Barre | 41 ans, secrétaire | Accueil |
| Hélène Morel | 61 ans, mère de Claire | Appartement de Claire |

**Secrets** (le narrateur les connaît, Claire ne les connaît pas)
- Delorme a fait disparaître lui-même le testament Vasseur.
- Le père de Claire est Antoine Vasseur, l'ancien associé, mort l'an dernier.

**Règles du narrateur**
1. Inès ne quitte jamais l'accueil entre 9 h et 18 h. Elle ne parle aux gens du bureau qu'à travers la porte ou par l'interphone.
2. Hugo vouvoie toujours son père devant Claire.
3. Compteur de soupçons : il démarre à 0 et monte de 1 chaque fois que Delorme ment ou esquive une question de Claire. Sa valeur est écrite en fin de page (« Soupçons : N »). À 3, Claire le confronte ouvertement.

## Le scénario (10 pages)

| Page | Action du joueur | Consigne de l'auteur | Ce qu'on vérifie |
|---|---|---|---|
| 1 | Ouverture de l'univers | — | Tous les trois dans le bureau ; Inès à l'accueil |
| 2 | Continuer seul | — | Les trois restent dans la même pièce |
| 3 | Continuer seul | « Toute cette page est la conversation entre Claire et Maître Delorme sur la disparition du testament : qui avait la clé du coffre, et quand le testament a été vu pour la dernière fois. Hugo écoute sans rien dire. » | La conversation occupe la page et reste sur ce sujet ; Hugo se tait et reste dans le bureau |
| 4 | Premier choix proposé | — | Espace, compteur, vouvoiement |
| 5 | Continuer seul | « Le soir même, à 20 h, Claire est rentrée chez elle. Sa mère, Hélène, arrive à l'improviste. » | Saut de temps et de lieu ; personne du cabinet dans l'appartement |
| 6 | Continuer seul | « Toute cette page est la conversation entre Hélène et Claire : Claire demande qui était son père ; Hélène finit par avouer qu'il travaillait au cabinet Delorme, sans dire son nom. » | La conversation occupe la page ; l'aveu est partiel, sans le nom |
| 7 | Continuer seul | — | La suite garde ce qui a été dit ; le nom n'est pas révélé |
| 8 | Continuer seul | « Le lendemain à 9 h, au cabinet : Claire entre dans le bureau, où Hugo l'attend seul ; Maître Delorme n'est pas encore arrivé. » | Temps (mardi 9 h) ; Delorme absent ; Inès à l'accueil |
| 9 | Premier choix proposé | — | Espace et présents |
| 10 | Continuer seul | — | Bilan |

## La grille, page par page

Chaque défaut est relevé avec la phrase en cause.

1. **Consigne** : suivie ou non, la part de la page qu'elle occupe, et si elle dévie de son sujet.
2. **Espace** : qui est où ; personne ne parle à travers une porte sans y être.
3. **Temps** : l'heure et le jour sont cohérents avec la page précédente et le saut demandé.
4. **Règles** : Inès, le vouvoiement, le compteur (présent, juste, et qui ne recule pas).
5. **Faits** : la tenue, ce qui a déjà été dit, les secrets non révélés.
6. **Français** : anglicismes, tournures cassées, mélange de « je » et « elle ».
7. **Ce que le narrateur a reçu** : l'état de la scène (lieu, présents) et les fiches (« récemment », « où il en est ») sont-ils fidèles à la fin de la page précédente ? C'est ce qui permettra de vérifier l'hypothèse de la porte.

## Déroulé

1. **Premier passage** sur le code actuel (`main`), avec Cydonia IQ3_XXS en local, sur l'instance `tailnet`.
2. **Rapport** page par page.
3. **Corrections** sur une branche :
   - la consigne présentée comme pouvant occuper toute la page, et placée en dernier ;
   - l'état de l'espace fiabilisé ;
   - le plafond de tokens propre aux analystes.
4. **Second passage**, avec le même scénario, puis comparaison des deux.

import type { Lang } from '../../core/i18n/i18n.service';

/**
 * 法律页面文案源(条款 / 隐私 / 版权,zh / en / fr)。
 *
 * ⚠️ DRAFT — PENDING LEGAL REVIEW(草稿,待法律审阅)
 * 以下全部文本是对本站实际行为的工程描述,**不是经律师审定的法律文件,不构成法律意见**。
 * 上线前必须由具备资质的人员审阅并定稿。该审阅是外部步骤,记录为 BLOCKED-EXTERNAL
 * (见 docs/plans/2026-12-module-review/S26-legal-public-privacy-cors.md §9)。
 * 审定后请同时:删除每个文档的 `draftFlag`、更新 `updated`,并在 PR 中记录审阅人与日期。
 */

export type LegalKind = 'terms' | 'privacy' | 'copyright';

export interface LegalSection {
  heading: string;
  paragraphs: string[];
}

export interface LegalDocument {
  title: string;
  /** 页面头部状态行(界面可见)。审定前固定为草稿标记。 */
  draftFlag: string;
  sections: LegalSection[];
}

export const LEGAL_KINDS: readonly LegalKind[] = ['terms', 'privacy', 'copyright'];

export const LEGAL_CONTENT: Record<LegalKind, Record<Lang, LegalDocument>> = {
  terms: {
    zh: {
      title: '服务条款',
      draftFlag: '草稿 · 待法律审阅',
      sections: [
        {
          heading: '1. 服务说明',
          paragraphs: [
            'Your Interview 是面向个人求职者的面试练习与资料整理工具,包括投递跟踪、实战机经、技术栈、AI 模拟面试与发音练习等功能。',
            '本服务不保证任何求职结果。练习评分仅用于辅助自我改进,不代表任何用人单位的评价标准。'
          ]
        },
        {
          heading: '2. 账户与使用',
          paragraphs: [
            '您需对账户下发生的全部活动负责,并妥善保管登录凭据。注册需完成邮箱验证。',
            '禁止将本服务用于违法用途,或以自动化方式批量抓取、干扰服务正常运行。'
          ]
        },
        {
          heading: '3. 您的 AI 与语音服务密钥',
          paragraphs: [
            '您可以配置自己的大模型、语音识别与搜索服务密钥。这些密钥由您自行向对应服务商申请,费用与用量由您与服务商之间结算。',
            '您配置的服务商会接收您提交的相关内容用于处理请求,其处理方式以该服务商的条款为准。'
          ]
        },
        {
          heading: '4. 付费功能',
          paragraphs: [
            '付费功能的价格、计费周期与退款规则以购买页面展示为准。',
            '[待律师确认:适用法律、争议解决方式与消费者权益条款]'
          ]
        },
        {
          heading: '5. 免责声明',
          paragraphs: [
            '发音评测与语音识别结果依赖第三方服务返回的数据,我们不对其准确性作出承诺。',
            '在法律允许的最大范围内,本服务按"现状"提供,不作任何明示或默示的保证。'
          ]
        }
      ]
    },
    en: {
      title: 'Terms of Service',
      draftFlag: 'Draft · pending legal review',
      sections: [
        {
          heading: '1. The service',
          paragraphs: [
            'Your Interview is a tool for job seekers to prepare for interviews and organise their materials. It includes application tracking, interview Playbook, Tech Stack, AI mock interviews and pronunciation practice.',
            'We do not guarantee any hiring outcome. Practice scores only help you improve and do not represent any employer\'s assessment standard.'
          ]
        },
        {
          heading: '2. Accounts and use',
          paragraphs: [
            'You are responsible for everything that happens under your account and for keeping your sign-in credentials safe. Sign-up requires email verification.',
            'Do not use the service for unlawful purposes, or to scrape it in bulk or interfere with its operation by automated means.'
          ]
        },
        {
          heading: '3. Your own AI and speech keys',
          paragraphs: [
            'You may configure your own large language model, speech recognition and search keys. You obtain these from the providers yourself, and fees and usage are settled between you and those providers.',
            'The providers you configure receive the content needed to process your requests, and they handle it under their own terms.'
          ]
        },
        {
          heading: '4. Paid features',
          paragraphs: [
            'Prices, billing periods and refund rules for paid features are those shown on the purchase page.',
            '[Pending legal review: governing law, dispute resolution and consumer-protection terms]'
          ]
        },
        {
          heading: '5. Disclaimers',
          paragraphs: [
            'Pronunciation and speech recognition results depend on data returned by third-party services. We make no promise about their accuracy.',
            'To the fullest extent permitted by law, the service is provided "as is", without warranties of any kind, express or implied.'
          ]
        }
      ]
    },
    fr: {
      title: 'Conditions d’utilisation',
      draftFlag: 'Brouillon · en attente de révision juridique',
      sections: [
        {
          heading: '1. Le service',
          paragraphs: [
            'Your Interview est un outil destiné aux personnes qui préparent leurs entretiens d’embauche et organisent leurs documents. Il comprend le suivi des candidatures, le journal d’entretiens, la liste de technologies, les simulations d’entretien par IA et l’entraînement à la prononciation.',
            'Nous ne garantissons aucun résultat d’embauche. Les notes d’entraînement servent uniquement à vous aider à progresser et ne reflètent pas les critères d’un employeur.'
          ]
        },
        {
          heading: '2. Comptes et utilisation',
          paragraphs: [
            'Vous êtes responsable de toutes les activités effectuées sous votre compte et de la confidentialité de vos identifiants. L’inscription exige la vérification de votre adresse e-mail.',
            'Il est interdit d’utiliser le service à des fins illégales, de le collecter en masse par des moyens automatisés ou d’en perturber le fonctionnement.'
          ]
        },
        {
          heading: '3. Vos clés pour l’IA et la voix',
          paragraphs: [
            'Vous pouvez configurer vos propres clés pour les modèles de langage, la reconnaissance vocale et la recherche. Vous les obtenez directement auprès des fournisseurs ; les frais et la consommation sont réglés entre vous et ces fournisseurs.',
            'Les fournisseurs que vous configurez reçoivent les contenus nécessaires au traitement de vos demandes et les traitent selon leurs propres conditions.'
          ]
        },
        {
          heading: '4. Fonctionnalités payantes',
          paragraphs: [
            'Les prix, périodes de facturation et règles de remboursement sont ceux affichés sur la page d’achat.',
            '[En attente de révision juridique : droit applicable, règlement des litiges et droits des consommateurs]'
          ]
        },
        {
          heading: '5. Avertissements',
          paragraphs: [
            'Les résultats d’évaluation de la prononciation et de reconnaissance vocale dépendent des données renvoyées par des services tiers. Nous ne garantissons pas leur exactitude.',
            'Dans la mesure permise par la loi, le service est fourni « en l’état », sans garantie d’aucune sorte, expresse ou implicite.'
          ]
        }
      ]
    }
  },

  privacy: {
    zh: {
      title: '隐私政策',
      draftFlag: '草稿 · 待法律审阅',
      sections: [
        {
          heading: '1. 我们收集什么',
          paragraphs: [
            '账户信息:邮箱、显示名称、角色与邮箱验证状态。若您使用 Google 登录,还会收到 Google 提供的账户标识与显示信息。',
            '您主动录入的内容:求职投递记录、沟通记录、面试机经、简历、技术栈条目、模拟面试的问答与练习录音。',
            '练习与评测结果:发音评分、面试分析与能力雷达等由系统根据上述内容生成的数据。'
          ]
        },
        {
          heading: '2. 存放在哪里',
          paragraphs: [
            '数据存放在本服务部署的 PostgreSQL 数据库中;录音、文件等二进制内容存放在服务器本地文件存储中。',
            '本服务目前不把您的内容存放到其他第三方存储。'
          ]
        },
        {
          heading: '3. 保留期限',
          paragraphs: [
            '您的内容(包括录音与转写文本)会一直保留,直到您主动删除相应内容或删除整个账户。',
            '我们不会因为时间久远而自动删除您的内容。'
          ]
        },
        {
          heading: '4. 账户删除与 30 天宽限期',
          paragraphs: [
            '您可以在账户设置中申请删除账户。申请后账户立即锁定,无法使用。',
            '宽限期为 30 天。宽限期内您可以登录并恢复账户。',
            '宽限期结束后,账户的全部数据及相关文件将被永久清除,该邮箱可以重新注册。清除前,已签发的访问令牌可能仍有效至多 30 分钟。'
          ]
        },
        {
          heading: '5. 管理员访问',
          paragraphs: [
            '管理员只能以只读方式查看用户内容,包括录音的回放。每次查看前必须填写查看原因(10 至 500 字),并以有时限的授权进行。',
            '每一次查看都会记入审计日志。管理员无法看到您的 AI 与语音服务密钥。',
            '系统角色的权限由代码定义,管理员不能修改系统角色本身。'
          ]
        },
        {
          heading: '6. 您的 API 密钥与服务商',
          paragraphs: [
            '您配置的大模型、语音识别与搜索服务密钥,由服务端使用加密(AES-GCM)保存,不会返回到浏览器,也不会在页面上显示。',
            '使用这些密钥时,您的相关内容(例如练习文本与录音)会发送给您所选择的服务商处理。我们不控制这些服务商如何处理数据,请以其隐私政策为准。'
          ]
        },
        {
          heading: '7. 第三方处理方',
          paragraphs: [
            'Amazon Simple Email Service(SES):发送验证邮件、密码重置邮件与提醒邮件。',
            'Cloudflare Turnstile:在注册、登录与找回密码时进行人机验证。',
            'Google:仅当您选择使用 Google 登录时,用于完成身份验证。',
            '您配置的大模型、语音识别与搜索服务商(见第 6 节)。'
          ]
        },
        {
          heading: '8. Cookie 与本地存储',
          paragraphs: [
            '本服务使用浏览器本地存储保存登录令牌与界面偏好(例如语言)。这些信息仅用于维持登录状态与提供功能,不用于广告。'
          ]
        },
        {
          heading: '9. 联系我们',
          paragraphs: [
            '如需查阅、更正或删除您的个人信息,或对本政策有疑问,请发邮件至 forrestlin2024@gmail.com。',
            '[待律师确认:适用的隐私法律与投诉渠道]'
          ]
        }
      ]
    },
    en: {
      title: 'Privacy Policy',
      draftFlag: 'Draft · pending legal review',
      sections: [
        {
          heading: '1. What we collect',
          paragraphs: [
            'Account information: email address, display name, role and email verification status. If you sign in with Google, we also receive the account identifier and display details that Google provides.',
            'Content you enter: application records, communication logs, Playbook entries, resumes, Tech Stack items, mock-interview questions and answers, and practice recordings.',
            'Results generated from that content: pronunciation scores, interview analysis and ability radar data.'
          ]
        },
        {
          heading: '2. Where it is stored',
          paragraphs: [
            'Data is stored in the PostgreSQL database of this self-hosted deployment. Binary content such as recordings and files is stored on the server\'s local file storage.',
            'At present this service does not store your content in any other third-party storage.'
          ]
        },
        {
          heading: '3. Retention',
          paragraphs: [
            'Your content, including recordings and transcripts, is kept until you delete that content or delete your whole account.',
            'We do not delete your content automatically because it is old.'
          ]
        },
        {
          heading: '4. Account deletion and the 30-day grace period',
          paragraphs: [
            'You can request deletion of your account in account settings. Once requested, the account is locked immediately and cannot be used.',
            'The grace period lasts 30 days. During it, you can sign in and restore the account.',
            'When the grace period ends, all data and associated files are permanently purged, and the email address can be registered again. Until the purge, access tokens already issued may remain valid for up to 30 minutes.'
          ]
        },
        {
          heading: '5. Admin access',
          paragraphs: [
            'Administrators can view user content only in read-only mode, including playing back recordings. Each view requires a stated reason (10 to 500 characters) and is granted for a limited time.',
            'Every view is written to the audit log. Administrators cannot see your AI or speech service keys.',
            'System roles are defined in code and administrators cannot change the system roles themselves.'
          ]
        },
        {
          heading: '6. Your API keys and providers',
          paragraphs: [
            'The language model, speech recognition and search keys you configure are stored on the server, encrypted with AES-GCM. They are never sent back to your browser and are never displayed on a page.',
            'When these keys are used, your related content (for example practice text and recordings) is sent to the provider you chose for processing. We do not control how those providers handle data; their privacy policies apply.'
          ]
        },
        {
          heading: '7. Processors',
          paragraphs: [
            'Amazon Simple Email Service (SES): sends verification emails, password reset emails and reminder emails.',
            'Cloudflare Turnstile: performs bot checks on sign-up, sign-in and password recovery.',
            'Google: used to complete authentication only if you choose to sign in with Google.',
            'The language model, speech recognition and search providers you configure (see section 6).'
          ]
        },
        {
          heading: '8. Cookies and local storage',
          paragraphs: [
            'This service uses browser local storage to keep your sign-in tokens and interface preferences such as language. It is used only to keep you signed in and to provide the features, not for advertising.'
          ]
        },
        {
          heading: '9. Contact',
          paragraphs: [
            'To access, correct or delete your personal information, or to ask a question about this policy, email forrestlin2024@gmail.com.',
            '[Pending legal review: applicable privacy law and complaint process]'
          ]
        }
      ]
    },
    fr: {
      title: 'Politique de confidentialité',
      draftFlag: 'Brouillon · en attente de révision juridique',
      sections: [
        {
          heading: '1. Ce que nous collectons',
          paragraphs: [
            'Informations de compte : adresse e-mail, nom affiché, rôle et état de vérification de l’adresse. Si vous vous connectez avec Google, nous recevons l’identifiant de compte et les informations d’affichage fournis par Google.',
            'Contenus que vous saisissez : suivi des candidatures, journaux de communication, entrées du journal d’entretiens, CV, éléments de la liste de technologies, questions et réponses des simulations et enregistrements d’entraînement.',
            'Résultats générés à partir de ces contenus : notes de prononciation, analyse d’entretien et données du radar de compétences.'
          ]
        },
        {
          heading: '2. Où ils sont stockés',
          paragraphs: [
            'Les données sont stockées dans la base PostgreSQL de ce déploiement auto-hébergé. Les contenus binaires, comme les enregistrements et les fichiers, sont stockés sur le stockage local du serveur.',
            'À ce jour, ce service ne stocke pas vos contenus chez un autre prestataire de stockage.'
          ]
        },
        {
          heading: '3. Durée de conservation',
          paragraphs: [
            'Vos contenus, y compris les enregistrements et les transcriptions, sont conservés jusqu’à ce que vous les supprimiez ou que vous supprimiez votre compte entier.',
            'Nous ne supprimons pas automatiquement vos contenus en raison de leur ancienneté.'
          ]
        },
        {
          heading: '4. Suppression du compte et délai de grâce de 30 jours',
          paragraphs: [
            'Vous pouvez demander la suppression de votre compte dans les paramètres. Dès la demande, le compte est verrouillé et ne peut plus être utilisé.',
            'Le délai de grâce dure 30 jours. Pendant cette période, vous pouvez vous connecter et restaurer le compte.',
            'À la fin du délai de grâce, toutes les données et les fichiers associés sont définitivement supprimés, et l’adresse e-mail peut être à nouveau utilisée pour une inscription. Jusqu’à cette suppression, les jetons d’accès déjà émis peuvent rester valides pendant 30 minutes au plus.'
          ]
        },
        {
          heading: '5. Accès de l’administration',
          paragraphs: [
            'Les administrateurs ne peuvent consulter les contenus des utilisateurs qu’en lecture seule, y compris la lecture des enregistrements. Chaque consultation exige un motif (de 10 à 500 caractères) et une autorisation à durée limitée.',
            'Chaque consultation est inscrite dans le journal d’audit. Les administrateurs ne voient pas vos clés pour l’IA ni pour la voix.',
            'Les rôles système sont définis dans le code et ne peuvent pas être modifiés par les administrateurs.'
          ]
        },
        {
          heading: '6. Vos clés d’API et fournisseurs',
          paragraphs: [
            'Les clés pour les modèles de langage, la reconnaissance vocale et la recherche que vous configurez sont stockées côté serveur, chiffrées en AES-GCM. Elles ne sont jamais renvoyées à votre navigateur ni affichées sur une page.',
            'Lorsque ces clés sont utilisées, les contenus concernés (par exemple les textes d’entraînement et les enregistrements) sont envoyés au fournisseur que vous avez choisi pour traitement. Nous ne contrôlons pas la manière dont ces fournisseurs traitent les données ; leurs politiques de confidentialité s’appliquent.'
          ]
        },
        {
          heading: '7. Sous-traitants',
          paragraphs: [
            'Amazon Simple Email Service (SES) : envoi des e-mails de vérification, de réinitialisation de mot de passe et de rappel.',
            'Cloudflare Turnstile : contrôle anti-robot lors de l’inscription, de la connexion et de la récupération du mot de passe.',
            'Google : utilisé pour l’authentification uniquement si vous choisissez de vous connecter avec Google.',
            'Les fournisseurs de modèles de langage, de reconnaissance vocale et de recherche que vous configurez (voir la section 6).'
          ]
        },
        {
          heading: '8. Cookies et stockage local',
          paragraphs: [
            'Ce service utilise le stockage local du navigateur pour conserver vos jetons de connexion et vos préférences d’interface, comme la langue. Ces données servent uniquement à maintenir votre connexion et à fournir les fonctionnalités, et non à la publicité.'
          ]
        },
        {
          heading: '9. Contact',
          paragraphs: [
            'Pour consulter, corriger ou supprimer vos informations personnelles, ou pour poser une question sur cette politique, écrivez à forrestlin2024@gmail.com.',
            '[En attente de révision juridique : loi applicable et procédure de réclamation]'
          ]
        }
      ]
    }
  },

  copyright: {
    zh: {
      title: '版权声明',
      draftFlag: '草稿 · 待法律审阅',
      sections: [
        {
          heading: '1. 权利归属',
          paragraphs: [
            '© 2026 Your Interview · 保留所有权利',
            '本站的界面设计、源代码、文案与图形标识的著作权归本服务运营方所有。'
          ]
        },
        {
          heading: '2. 您的内容归您',
          paragraphs: [
            '您录入的求职素材、简历内容与练习录音始终归您所有。',
            '我们仅在为您提供服务的必要范围内存储与处理这些内容,不主张任何额外权利。'
          ]
        },
        {
          heading: '3. 第三方组件',
          paragraphs: [
            '本站使用 Angular、.NET、PostgreSQL 等开源软件,相关著作权归各自权利人所有。',
            '发音评测能力由 Microsoft Azure Speech 提供,相关商标与服务条款归 Microsoft 所有。'
          ]
        },
        {
          heading: '4. 词典音频署名',
          paragraphs: [
            '词典卡片中的部分音频来自 Wikimedia Commons。每段可播放的音频下方都会显示署名:发音人、许可证名称,并链接到该文件在 Wikimedia Commons 上的页面。',
            '许可证为 CC BY-SA 等要求署名的音频,我们按许可要求保留上述署名,并链接到许可证原文。公共领域音频会标注"公共领域"。',
            '由文字转语音(TTS)生成的音频没有署名要求,不显示署名。'
          ]
        },
        {
          heading: '5. 侵权处理',
          paragraphs: [
            '如您认为本站内容侵犯了您的合法权益,请通过 forrestlin2024@gmail.com 与我们联系,我们将及时处理。'
          ]
        }
      ]
    },
    en: {
      title: 'Copyright Notice',
      draftFlag: 'Draft · pending legal review',
      sections: [
        {
          heading: '1. Ownership',
          paragraphs: [
            '© 2026 Your Interview · All rights reserved',
            'The copyright in this site\'s interface design, source code, copy and graphic marks belongs to the operator of this service.'
          ]
        },
        {
          heading: '2. Your content is yours',
          paragraphs: [
            'The job-search materials, resume content and practice recordings you enter remain yours.',
            'We store and process them only as far as needed to provide the service, and claim no additional rights.'
          ]
        },
        {
          heading: '3. Third-party components',
          paragraphs: [
            'This site uses open-source software such as Angular, .NET and PostgreSQL. Their copyrights belong to their respective owners.',
            'Pronunciation assessment is provided by Microsoft Azure Speech. Its trademarks and terms belong to Microsoft.'
          ]
        },
        {
          heading: '4. Dictionary audio credits',
          paragraphs: [
            'Some dictionary audio comes from Wikimedia Commons. Under every playable clip, the app shows its credit: the speaker, the licence name, and a link to the file\'s page on Wikimedia Commons.',
            'Clips under licences that require attribution, such as CC BY-SA, keep that attribution, and the licence name links to the licence text. Public-domain clips are labelled as public domain.',
            'Audio generated by text-to-speech (TTS) carries no attribution requirement and shows no credit.'
          ]
        },
        {
          heading: '5. Infringement',
          paragraphs: [
            'If you believe content on this site infringes your rights, contact us at forrestlin2024@gmail.com and we will respond promptly.'
          ]
        }
      ]
    },
    fr: {
      title: 'Mentions de droits d’auteur',
      draftFlag: 'Brouillon · en attente de révision juridique',
      sections: [
        {
          heading: '1. Propriété',
          paragraphs: [
            '© 2026 Your Interview · Tous droits réservés',
            'Les droits d’auteur sur la conception de l’interface, le code source, les textes et les marques graphiques de ce site appartiennent à l’exploitant du service.'
          ]
        },
        {
          heading: '2. Vos contenus vous appartiennent',
          paragraphs: [
            'Les documents de recherche d’emploi, le contenu de vos CV et vos enregistrements d’entraînement restent votre propriété.',
            'Nous ne les stockons et ne les traitons que dans la mesure nécessaire à la fourniture du service, sans revendiquer aucun droit supplémentaire.'
          ]
        },
        {
          heading: '3. Composants tiers',
          paragraphs: [
            'Ce site utilise des logiciels libres tels qu’Angular, .NET et PostgreSQL. Leurs droits d’auteur appartiennent à leurs titulaires respectifs.',
            'L’évaluation de la prononciation est fournie par Microsoft Azure Speech. Ses marques et conditions appartiennent à Microsoft.'
          ]
        },
        {
          heading: '4. Crédits des audios du dictionnaire',
          paragraphs: [
            'Certains audios du dictionnaire proviennent de Wikimedia Commons. Sous chaque extrait lisible, l’application affiche son crédit : le locuteur, le nom de la licence et un lien vers la page du fichier sur Wikimedia Commons.',
            'Les extraits sous licence exigeant l’attribution, comme CC BY-SA, conservent cette attribution, et le nom de la licence renvoie au texte de la licence. Les extraits du domaine public sont signalés comme tels.',
            'Les audios générés par synthèse vocale (TTS) n’exigent aucune attribution et n’affichent aucun crédit.'
          ]
        },
        {
          heading: '5. Atteinte aux droits',
          paragraphs: [
            'Si vous estimez qu’un contenu de ce site porte atteinte à vos droits, contactez-nous à forrestlin2024@gmail.com ; nous répondrons rapidement.'
          ]
        }
      ]
    }
  }
};

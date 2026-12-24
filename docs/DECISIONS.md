# Decisions

Technical decisions. Business decisions belong in [PENDING_REQUIREMENTS.md](PENDING_REQUIREMENTS.md).

| No. | Decision | Reason |
|---|---|---|
| D-01 | Dapper only, no Entity Framework | HRMS uses Dapper. One way to reach data is easier for one maintainer |
| D-02 | Three projects as in HRMS, without its empty Utility project | Familiar structure, nothing unused |
| D-03 | One service and one page for seven simple masters, driven by `MasterDefinition` | They behave the same. Seven copies would drift apart. A master that needs its own behaviour gets its own service, as Company and Employee have |
| D-04 | Designation, grade, location and employment type can be shared or belong to one company | Avoids entering the same designation in every company while allowing exceptions |
| D-05 | Permissions are loaded from the database on every request | Removing access works at once. The cost is a few indexed queries |
| D-06 | Sessions in PostgreSQL | They survive an IIS recycle and can be ended centrally |
| D-07 | Permissions are evaluated for the selected company | One rule everywhere, no mixing of companies on a screen. Group reports in Phase 5 will be the exception |
| D-08 | Forms carry the company they were opened in; saving is refused if it changed in another tab | Prevents saving into the wrong company |
| D-09 | Administrators can only give or remove access they hold themselves | Stops a company administrator from raising their own or a colleague's rights |
| D-10 | Records outside the user's reach answer "not found" | Does not reveal that they exist |
| D-11 | Migrations are embedded, checksummed and run on command, not at startup | The web account does not need rights to change tables, and an upgrade is a deliberate step |
| D-12 | The audit trail stores before-and-after values as JSON | It is only displayed. Business data stays relational |
| D-13 | Strict Content-Security-Policy with no inline code | The strongest simple defence against script injection. A test keeps it true |
| D-14 | Tests run the real application on a real PostgreSQL | Constraints, triggers and SQL are part of the behaviour. Mocks would miss them |
| D-15 | No ECharts yet; dashboard bars are plain HTML | One small bar list does not justify the library. It arrives with the first real chart |
| D-16 | Light theme with the logo's blue; gold only as a small accent | Gold text is not readable on white |
| D-17 | In-app notifications only | Corporate email is not confirmed (P-14) |
| D-18 | Records are deactivated, never deleted | History and links must stay valid |
| D-19 | Reminders run in a hosted service of the website, not in Hangfire | One periodic check does not justify a scheduler with its own tables and dashboard. The cost: it runs only while the site runs, so IIS must keep it started |
| D-20 | One row per vacancy instead of counters | Overhiring and wrong totals become impossible, and an offer can point to its vacancy |
| D-21 | A published workflow version is immutable; a change is a new version | A request is always judged by the rules it started with, and history can be explained |
| D-22 | Uploaded files on disk, their details in the database | Keeps the database and its backups small. Files and database must be backed up together |
| D-23 | Approvers see requests from every company in one inbox | They approve for people, not for a selected company |
| D-24 | A candidate is one person for the group with one profile per company | Avoids duplicates across companies and still hides one company's CTC, resume and feedback from another |
| D-25 | "Interview in progress" and "Feedback pending" are worked out from the interviews and never stored | A stored stage would need a job that moves it at the right minute and could disagree with the calendar |
| D-26 | Dropping a card opens the form of that step | The board cannot skip a rule, because it has no way of its own to move anything |
| D-27 | Selection approval is one recommendation and one confirmation, not a workflow of the approval engine | The business asked for exactly these two steps (P-36). The engine serves the management approval in Phase 4 |
| D-28 | PdfPig reads text from PDF resumes; Word files are read with .NET itself | Free, runs locally, and no resume leaves the server |
| D-29 | The funnel is drawn as plain HTML bars, still without ECharts | Six numbers in a fixed order. The library waits for the reports in Phase 5 |
| D-30 | MigraDoc writes the letters | MIT licence, no browser or Office on the server. QuestPDF is free only below a turnover limit, which would have to be checked for the group |
| D-31 | Letters are text with fields such as `{{CandidateName}}`, not Word files | HR can edit them in the browser, an unknown field is refused at saving, and the result looks the same every time. Special layouts can be uploaded as PDF |
| D-32 | The stages after selection are worked out, not stored | Five records with their own status would otherwise need a sixth that repeats them |
| D-33 | An upload link is stored as a hash and shown once | A copy of the database must not open anybody's upload page |
| D-34 | A salary revision is a new row, and submitted terms cannot be changed | What was approved must stay what was approved |
| D-35 | HR records the candidate's answer | Without corporate email (P-14) and a candidate login, an online acceptance would prove little |
| D-36 | A joining is its own record, created when the offer letter is accepted | It has its own dates, checklist and end. A second offer after a no-show starts a new one and the first stays in the history |
| D-37 | A confirmed joining is final, by trigger | It fills a position, closes requisitions and is counted in reports. Undoing it silently would falsify all three (P-57) |
| D-38 | A report is one query and a list of columns | Page, chart, totals and Excel are the same code for all reports, so they cannot disagree and a new report is one entry |
| D-39 | Reports read the live tables, without a data warehouse or stored totals | Fast enough with 90,000 applications (see TESTING). Stored totals could disagree with the records |
| D-40 | "All my companies" uses the existing right to see reports, company by company | No second kind of access to maintain, and nobody sees more in the group view than in the single ones |
| D-41 | ECharts, only the build with common charts, drawn on canvas | Free (Apache-2.0), works offline and under the strict Content-Security-Policy. Every chart has its table beside it |
| D-42 | Handover to HRMS is an Excel file and a mark, no connection | HRMS must not be changed, and its interface is undecided (P-12) |
| D-43 | No separate Windows service | The website runs the reminders itself (D-19). IIS keeps it started |
| D-44 | The tests run with the database rights of the website | Rights that are missing in production are found in a test. The first run found one |
| D-45 | The tests have their own connection, apart from the settings of the website | The website points to the shared UAT server. The tests create and drop databases and a role, which must never happen there |

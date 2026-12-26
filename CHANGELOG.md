# Changelog

What a person using Karry can now do or will see differently, newest first. Numbers are pull requests. Kept since
December 2026; earlier work is in the [phase trackers](docs/04-phases).

## Unreleased

### Added

- Stock can be moved from one bin of a store to another, and stock that came before the store had bins can be put in one,
  so that it can be issued.
- The currency of a site or of the company cannot change while stock, or goods on the road, are valued in the present one.
  Before, the change was accepted and nothing could be received afterwards.
- Goods can be sent from one store to another in the portal: prepared, dispatched, then received into the other store's
  bins. A transfer past its expected day is shown as late.
- What is missing, damaged or extra when a transfer arrives is written down. Someone who neither sent nor received it says
  what became of it: it arrived after all, it went back, or it is written off.
- The storekeeper signs for goods on the store tablet with no network: the supplier, the delivery note and what came. They
  count in the stock once the office has given their prices, on a new screen of the store in the portal. The office is
  warned when the same delivery note was typed there too.
- Signed issues to settle: when the stock could not post an issue signed on the store tablet, the office sees why, corrects
  the lot, serial numbers or bin and posts it, or closes it with a reason.
- A tablet can be added for a store. The storekeeper hands parts over with no network: they scan or find the part, choose
  the work order or the machine, and both people sign on the tablet. It warns when it counts too little, and does not block.
- Parts can be issued from a store to a work order, or to a machine with a reason, at the store's average cost; stock never goes below zero (#546). A work order shows what the parts issued to it cost (#547). Items followed by lot or serial number are issued by naming the lot or each piece (#548). Unused parts come back to the store at what they cost, and off the work order (#549). Worn parts taken off a machine are kept in a quarantine store, at no value, to be refurbished or scrapped (#550). A store's stock can be corrected with a reason, once a second person approves (#551). The nightly stock check also compares lots in bins, returns with their issues, and the costs work orders were told of (#552). In the portal, a storekeeper issues parts and takes unused ones back, and a work order shows what its issued parts cost (#553). Adjustments are submitted and approved there too, and worn parts put in quarantine (#554). A replacement offers the serial numbers issued to its work order, and costs are shown in each currency (#555).
- A store's Opening balances screen: submit lines for another person to approve or reject (the person who submitted cannot approve), and the store page lists its bins, adds and archives them (#545).
- Stores have a Stock screen (quantity, average cost, value and where each item is put; a person who may not see costs sees a dash) and a Receive goods screen with lines for lots, serial numbers and bins. A receipt sent twice because the answer was lost is posted once (#544).

### Fixed

- A transfer takes out of the store the pieces counted when it was prepared, even if the size of the pack was changed since.
  Once an item has had stock, its packs keep their size; a new pack can be added.
- A work order's report, its costs and a maintenance plan are no longer saved over what someone else changed meanwhile: the
  form keeps what was typed, says so and asks which of the two to keep. Before, saving the report in the office could erase
  the hours a mechanic had just sent from the tablet.
- A stop recorded while the machine was still down can be ended, from the machine's stops. Before, it could not, and the
  machine's availability kept falling.
- The people of a site see all their work orders even when other sites have many newer ones, and the list says when it does
  not show everything.
- Work can no longer be started on a machine that was retired after the work was planned.
- Pressing again after the network was lost no longer makes a second work order, maintenance plan or stop.
- Services due after many hours or kilometres now count all the verified work of a machine since the last service, and the
  hours of a period, the stops of a shift and a part's wear chart go back as far as they are asked for; before, only the
  latest entries were read.
- Work signed on a tablet without a network is dated when it was done, not when the tablet found a network: downtime,
  repair times and the next service count from there.
- A part's days left are the same in the replacement outlook, the proposed stops and on the machine while a meter stands
  failed, and a part fitted on a machine whose meter had already failed is no longer charged the days before it was fitted.
- A weekly task is no longer due soon again the day after it was done, and the chart of a part that hardly wears opens.
- A stock posting that was refused can be sent again unchanged once the stock is right; before, it got the old refusal back.
- Someone who left the company is no longer named a store's keeper.
- A weighbridge desk downloads only what changed; before, it downloaded all its data at every refresh.
- An opening balance is no longer approved when one of its items changed since it was submitted, nor into an archived
  store, and one store has at most one waiting (#541).
- A mechanic who only has a tablet PIN can now be planned for work, sees it as theirs on the tablet and is told of
  it; before, the planning list did not offer them (#527).

### Added

- Each night every company's stock is checked against its ledger; a difference is logged for someone to look into (#543).
- A store can have bins; goods received say which bin they go into, and a store's stock says where it is put (#542).
- A store's opening balance can be imported from an Excel sheet; it waits for approval like one typed in (#540).
- A store's opening balance is submitted by one person and counts only when another approves it (#539).
- Goods followed by lot or serial number can be received, and a serial number found again (#538).
- Goods can be received into a store through the API (#537): each store then knows what it holds and what it is worth,
  at a weighted average cost. An item that has had stock keeps its unit.
- QR labels for stock items, printed on the same A4 sheets as the machines’, from the item list or one item (#536).
- Stock items have their own screens in the portal: find one by code, name or part number, add it with its part numbers
  and packs, change it, archive it (#535).
- Stores have their own screens in the portal: the list, a store’s name and kind, and who keeps it (#534).
- A store can name who is responsible for it, from which day to which, through the API (#533). A duty is ended, never
  removed.
- Stock items can be loaded from an Excel file under Imports, one row per item, matched by its code (#532).
- A company can keep its list of stock items through the API: code, name, unit, packs, part numbers and how each is
  followed (#531). There is no screen for it yet.
- A company can keep its list of stores through the API: central, site and workshop stores, each on a site, limited
  by the plan (#530). There is no screen for it yet.
- Help articles for maintenance, in French and English: report a breakdown, do a repair from the tablet, plan and
  verify a work order, fit and order parts, set up a service plan and group a stop (#528).
- Karry now raises a procurement alert when a fitted part has no more days left than it takes to get a new one, with
  an order-by date, and follows it to its arrival (#485).
  The site's planners and storekeepers are notified, and its managers once if the date to order passes (#486).
  The portal lists them under Maintenance, "Parts to order", where each is followed to its arrival and the buffer is set (#487).
  The chosen ones can be taken out as an Excel purchase request (#488).
- Maintenance work orders, through the API: asked for, approved, scheduled, started, reported on, completed, verified and
  closed, or cancelled, each step by the people who may take it, with a number that never repeats (#490).
  What a work order cost (labour from the hours and a rate, parts, external services) can be entered, and is seen only by
  those who may see costs (#491). The site's mechanics are told of scheduled work, and its planners and managers of
  finished work to verify (#492).
  The portal lists the work orders under Maintenance, asks for new ones and moves them through their steps (#493); the mechanics report what was done and those who may see costs enter and read them (#494).
  Work is planned only for people who may do work on the site: the picker offers exactly those, and scheduling refuses anyone else (#495).
- Preventive maintenance plans, through the API: a plan for a machine type or for one machine, with tasks done every so many
  hours, kilometres or days (whichever comes first), their checklist, parts kit and duration. What is due is calculated
  from the machine's verified use (#496).
  A list says what is due on each machine (ok, due soon, overdue), counted from the day the task was last done or accepted; the planner can say when a task was last done, and the company sets how soon "due soon" is (#497).
  Every night each task that is due soon or overdue gets a work order to approve, once, and the site's planners are told (#498).
  The portal has a service plans page: what is due on each machine, the plans and their tasks (checklist, parts kit, duration), the last-done date of a task on a machine, and the due-soon window (#499).
  The due list says its units in words, and the work orders plans make carry no English words; the P4.7 slice plan is written.
  Scheduled work is told to the mechanics it is planned for, each by name (#501). An operator's breakdown, signed on the tablet with a photo and a "machine stopped" flag, becomes a corrective work order to approve, and the site's planners are told (#502).
  The tablet downloads the site's scheduled and in-progress work orders with its other data, with no costs (#503).
  A mechanic's signed report from the tablet, with hours, parts, lines done and a signed completion, is added to the work order, and kept with flags when the work order moved on (#504).
  The field app has a Maintenance entry: report a breakdown with a photo, see the site's scheduled work offline, and sign a report with hours, parts, lines done and the completion (#505).
  Verifying a replacement work order takes the old part off the machine and puts the new one on the same position, in the same save, at the time the work was done (#506); the portal asks for the meters, the reason and the new serial number when verifying a replacement (#507).
  Downtime of a machine can be listed, recorded by hand with a cause and corrected, through the API (#508); the replacement dialog asks for the meters as they were when the work was completed.
  Downtime is now kept by work orders themselves: a breakdown opens it when the operator saw the machine stop, work that needs the machine stopped opens it when it starts, completion or cancellation closes it, a rework reopens it (#509).
  The stops operators record on verified shifts show in a machine's downtime, placed at the end of their shift and marked as estimates (#510).
  Availability, mean time to restore and time between failures of a type of machine, per machine and in total, through the API (#511).
  A maintenance overview page (availability, time to restore and between failures by type of machine, work waiting by age, open alerts) and, on each machine, its downtime with a form to record a stop and correct a cause (#512).
  The overview can be filtered by site, and its work waiting is counted over all work orders, not only the newest 500 (#513).
  The API proposes stops that do several due tasks and worn parts of a machine at once, saying how early each is done (#515).
  A planner can accept a proposed stop with a date and mechanics: each item gets its scheduled work order (#516).
  A grouped stops page in the portal shows the proposals and plans a chosen one (#517).
  The API gives a fitted part's wear over time, where it is heading and the day to order its replacement (#519).
  A machine's page shows the days each part has left, soonest first, and a part's wear chart with its order day and a table of the figures (#520).
  The maintenance overview lays out the next 90 days' part replacements, with the day to order and those already scheduled (#521).
  A company without maintenance can read its own machine count and this month's verified operating hours, for the upgrade preview (#522).
  A company administrator can ask for a feature their plan lacks; platform operators list and close these requests (#523).
  A company without maintenance sees its own figures and a request button on the maintenance pages, and the operator
  console lists who is asking (#524).
  The nightly job mutation-tests the remaining-life and grouped-stop rules, 75 % at least (#525).
  Browser tests open the maintenance overview, the grouped stops and a wear chart (#526).
- Preventive maintenance plans, through the API: a plan for a machine type or for one machine, with tasks done every so many
  hours, kilometres or days (whichever comes first), their checklist, parts kit and duration; what is due is calculated
  from the verified use of the machine (#496).
- A failed meter no longer stops the days-left figure: it is estimated from the machine's usual day and the site's
  working days since, and marked as an estimate (#484).
- Each part still on a machine shows how many days it has left, with the calculation behind it, from the verified
  shift hours of the last weeks (at least 7 days of them) (#483).
- A machine's page lists its fitted parts: fit one, take it off with a reason, and see how long it lasted against its
  rated life (plans with maintenance) (#480, #481).
- A catalogue of wear parts for maintenance, with a starter library and an Excel import, under
  "Maintenance" in the sidebar (plans with maintenance) (#476, #477, #478).
- Several alerts of one site can be put into one case from the alerts screen (#458).
- A case can be given to a colleague, picked from the people allowed to handle cases at its site (#457).
- Help articles in French and English for fuel, weighing, alerts, ticket reversals and other fuel use (#456, #459).
- A link to the portal ending in `?lang=fr`, `en` or `ar` opens it, sign-in page included, in that language for a
  first-time visitor (#460).
- The machine page shows, beside the office's last meter reading, the latest one recorded on a shift (#461).
- At the start of a shift, a meter no shift has read yet shows the office's last reading (#462).
- The refuel screen on the tablet shows the machine's last refuel, its last meter reading and its tank size (#451).

### Changed

- Site and company pages read as a summary for people who cannot change them; a machine opens on its summary, with
  "Edit the details" (#475).
- The tablet's home screen shows only what can be done: the two "Soon" buttons are gone (#474).
- The fuel level at the start and end of a shift is set with large buttons instead of a thin slider (#473).
- A long drop-down list, such as countries or audit events, stays on the screen and scrolls (#472).
- The audit log names each kind of record and each event in words, and its filters offer them in lists
  (#468, #472).
- The tablet's language can be chosen before it is enrolled and on its unlock screen; the company colour can be picked,
  not only typed (#465).
- Correcting a shift entry starts from figures written with a decimal comma in French; density columns name their unit
  (#464).
- Sending a refuel from a tablet is faster for a company with many machines, and so is making the demo company (#463).
- A case can only be given to someone allowed to handle cases at its site (#455).

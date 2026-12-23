// Tags-only update of the live Workshop item: no content, description, title or preview is sent.
// Run with Steam open and logged in as the item's owner:  node .circinus/scratch/set-tags.js
const steamworks = require("D:/CircinusApp/resources/steamworks.js");
const client = steamworks.init(294100);
const itemId = 3776015553n;
const tags = ["Mod", "1.6", "1.7"];
client.workshop.updateItem(itemId, { tags }, 294100)
  .then(r => { console.log("tags set:", tags.join(", "), r); process.exit(0); })
  .catch(e => { console.error("failed:", e); process.exit(1); });

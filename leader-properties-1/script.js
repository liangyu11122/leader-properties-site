const properties = [
  {
    id: "8730654",
    title: "Sunlit North-Facing Apartment with Separate Study & Double Parking",
    address: "18/16-20 Grosvenor Street Croydon NSW",
    price: "$920,000 - $960,000",
    method: "For Sale",
    beds: 2,
    baths: 2,
    cars: 2,
    image: "assets/property-croydon.jpg",
    link: "#property-8730654"
  },
  {
    id: "8724581",
    title: "North-Facing One-Bedroom Apartment in the heart of Burwood",
    address: "504/6 Railway Parade Burwood NSW",
    price: "Contact Agent",
    method: "For Sale",
    beds: 1,
    baths: 1,
    cars: 0,
    image: "assets/property-burwood.jpg",
    link: "https://www.leaderproperties.com.au/sale/nsw/inner-west/burwood/residential/apartment/8724581"
  },
  {
    id: "8689718",
    title: "Spacious Ground Floor Living with Dual Courtyards | Walk to Station",
    address: "106/81A Lord Sheffield Circuit Penrith NSW",
    price: "$750,000 - $780,000",
    method: "For Sale",
    beds: 3,
    baths: 2,
    cars: 2,
    image: "assets/property-penrith.jpg",
    link: "https://www.leaderproperties.com.au/sale/nsw/western-sydney/penrith/residential/apartment/8689718"
  },
  {
    id: "8686760",
    title: "Contemporary Two-Bedroom Apartment with Entertainer's Balcony in the Heart of Hornsby",
    address: "56/4-10 Pound Road Hornsby NSW",
    price: "Contract Agent",
    method: "For Sale",
    beds: 2,
    baths: 2,
    cars: 1,
    image: "assets/property-hornsby.jpg",
    link: "https://www.leaderproperties.com.au/sale/nsw/north-shore-upper/hornsby/residential/apartment/8686760"
  }
];

const sales = [
  {
    title: "903/36-38 Victoria Street Burwood NSW",
    price: "$ 735,000",
    beds: 1,
    baths: 1,
    cars: 1,
    image: "assets/sale-victoria.jpg"
  },
  {
    title: "11/20 Belmore Street Burwood NSW",
    price: "$ 925,000",
    beds: 2,
    baths: 2,
    cars: 1,
    image: "assets/sale-belmore.jpg"
  },
  {
    title: "G2/2 Saxby Close Botany NSW",
    price: "",
    beds: 1,
    baths: 1,
    cars: 1,
    image: "assets/sale-botany.jpg"
  },
  {
    title: "9/38 Belmore Street Burwood NSW",
    price: "$ 843,000",
    beds: 2,
    baths: 2,
    cars: 1,
    image: "assets/sale-burwood.jpg"
  }
];

const agents = [
  {
    id: "592072",
    name: "Xiang (john) Zhou",
    email: "johnz@leaderproperties.com.au",
    phone: "0400 706 821",
    image: "assets/agent-john.jpg"
  },
  {
    id: "592073",
    name: "Jeffrey Su",
    email: "jeffreysu@leaderproperties.com.au",
    phone: "0412 817 991",
    image: "assets/agent-jeffrey.jpg"
  },
  {
    id: "592078",
    name: "Sze Wan (nickie) Ma",
    email: "nickie@leaderproperties.com.au",
    phone: "0425 246 236",
    image: "assets/agent-nickie.jpg"
  },
  {
    id: "592079",
    name: "Wan Hao (michelle) Cai",
    email: "michellecai@leaderproperties.com.au",
    phone: "0410 768 768",
    image: "assets/agent-michelle.jpg"
  }
];

const routes = [
  "home",
  "buying",
  "renting",
  "selling",
  "resources",
  "about",
  "contact",
  "property-8730654"
];

function featureList(item) {
  return `
    <ul class="feature-row" aria-label="Property features">
      <li><strong>${item.beds}</strong><span>bed</span></li>
      <li><strong>${item.baths}</strong><span>bath</span></li>
      ${item.cars ? `<li><strong>${item.cars}</strong><span>car</span></li>` : ""}
    </ul>
  `;
}

function propertyCard(item) {
  return `
    <article class="property-card" data-crm-property-id="${item.id}">
      <a class="property-media" href="${item.link}">
        <img src="${item.image}" alt="${item.title}">
        <span class="status-pill">${item.method}</span>
      </a>
      <div class="property-body">
        <h3><a href="${item.link}">${item.title}</a></h3>
        <p class="address">${item.address}</p>
        ${featureList(item)}
        <p><strong>${item.price}</strong></p>
      </div>
      <div class="property-actions">
        <button type="button" data-open-modal="favourite" data-property-id="${item.id}">Favourite</button>
        <button type="button" data-open-modal="enquiry" data-property-id="${item.id}">Email</button>
      </div>
    </article>
  `;
}

function saleItem(item) {
  return `
    <article class="sale-item">
      <img src="${item.image}" alt="${item.title}">
      <div>
        <h3>${item.title}</h3>
        <p>${item.price || "Sold"}</p>
      </div>
      ${featureList(item)}
    </article>
  `;
}

function agentCard(item) {
  return `
    <article class="agent-card">
      <img src="${item.image}" alt="${item.name}">
      <h3>${item.name}</h3>
      <p>${item.email}</p>
      <a href="tel:${item.phone.replaceAll(" ", "")}">${item.phone}</a>
      <button class="agent-email" type="button" data-open-modal="agent" data-agent-id="${item.id}">Email agent</button>
    </article>
  `;
}

function renderLists() {
  document.querySelectorAll('[data-list="latest"], [data-list="buying"]').forEach((node) => {
    node.innerHTML = properties.map(propertyCard).join("");
  });

  document.querySelectorAll('[data-list="sales"], [data-list="sales-copy"]').forEach((node) => {
    node.innerHTML = sales.map(saleItem).join("");
  });

  document.querySelectorAll('[data-list="agents"]').forEach((node) => {
    node.innerHTML = agents.map(agentCard).join("");
  });
}

function currentRoute() {
  const route = window.location.hash.replace("#", "") || "home";
  return routes.includes(route) ? route : "home";
}

function showRoute() {
  const route = currentRoute();
  document.querySelectorAll(".page-view").forEach((page) => {
    page.classList.toggle("is-active", page.dataset.page === route);
  });
  document.querySelectorAll("[data-route]").forEach((link) => {
    link.classList.toggle("is-active", link.dataset.route === route);
  });
  document.querySelector(".primary-menu")?.classList.remove("is-open");
  document.querySelector(".menu-pill")?.setAttribute("aria-expanded", "false");
  window.scrollTo({ top: 0, behavior: "smooth" });
}

function openModal(type, propertyId) {
  const modal = document.getElementById(`${type}-modal`);
  if (!modal) return;

  const propertyInput = modal.querySelector('[name="property_id"]');
  if (propertyInput) propertyInput.value = propertyId || "";
  const agentInput = modal.querySelector('[name="id"]');
  if (agentInput) agentInput.value = propertyId || "";

  modal.showModal();
  document.body.classList.add("modal-open");
}

function bindEvents() {
  document.querySelector(".menu-pill")?.addEventListener("click", (event) => {
    const menu = document.querySelector(".primary-menu");
    const isOpen = menu.classList.toggle("is-open");
    event.currentTarget.setAttribute("aria-expanded", String(isOpen));
  });

  document.querySelectorAll("[data-hero-tab]").forEach((button) => {
    button.addEventListener("click", () => {
      document.querySelectorAll("[data-hero-tab]").forEach((item) => item.classList.remove("is-active"));
      button.classList.add("is-active");
      const form = document.querySelector(".hero-search-form");
      const routesByTab = {
        buy: "#buying",
        rent: "#renting",
        sold: "#selling",
        agents: "#agents"
      };
      if (form) form.setAttribute("action", routesByTab[button.dataset.heroTab] || "#buying");
    });
  });

  document.addEventListener("click", (event) => {
    const trigger = event.target.closest("[data-open-modal]");
    if (!trigger) return;
    openModal(trigger.dataset.openModal, trigger.dataset.propertyId || trigger.dataset.agentId);
  });

  document.querySelectorAll("dialog").forEach((dialog) => {
    dialog.addEventListener("close", () => document.body.classList.remove("modal-open"));
  });

  document.querySelectorAll("form").forEach((form) => {
    form.addEventListener("submit", (event) => {
      if (form.classList.contains("property-search")) return;
      if (form.classList.contains("hero-search-form")) {
        event.preventDefault();
        const action = form.getAttribute("action") || "#buying";
        window.location.hash = action.replace("#", "");
        return;
      }
      event.preventDefault();
      const button = form.querySelector("button[type='submit']");
      if (button) {
        button.textContent = "Sent";
        button.disabled = true;
        setTimeout(() => {
          button.textContent = button.closest(".modal-form") ? "Submit" : "Send";
          button.disabled = false;
        }, 1800);
      }
    });
  });

  window.addEventListener("hashchange", showRoute);
}

renderLists();
bindEvents();
showRoute();

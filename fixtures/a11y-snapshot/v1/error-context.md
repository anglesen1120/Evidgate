# Instructions

- Following Playwright test failed.
- Explain why, be concise, respect Playwright best practices.
- Provide a snippet of code with the fix, if possible.

# Test info

- Name: login.spec.ts >> signs a member in
- Location: tests/login.spec.ts:6:1

# Error details

```
Error: expect(locator).toBeVisible() failed

Locator: getByText('Welcome back')
Expected: visible
Timeout: 5000ms
Error: element(s) not found
```

# Page snapshot

```yaml
- banner [ref=e2]:
  - link "Demo shop home" [ref=e3] [cursor=pointer]:
    - /url: https://shop.example.test/?session=synthetic-session-value
- main [ref=e4]:
  - heading "Sign in" [level=1] [ref=e5]
  - alert [ref=e6]: "Wrong password for qa.user@example.test"
  - form "Sign in" [ref=e7]:
    - textbox "Email" [ref=e8]: qa.user@example.test
    - textbox "Password" [ref=e9]: Synthetic-Passw0rd!
    - textbox "One-time code" [active] [ref=e10]: "493021"
    - searchbox "Company" [ref=e11]:
      - /placeholder: Start typing
      - text: Contoso Synthetic Ltd
    - checkbox "Remember me" [checked] [ref=e12]
    - checkbox "All newsletters" [checked=mixed] [ref=e13]
    - combobox "Country" [expanded] [ref=e14]:
      - option "Vietnam" [selected]
      - option "Germany"
    - spinbutton "Seats" [ref=e15]: "250"
    - button "Sign in" [disabled] [ref=e16]
  - button "Show code 493021" [pressed=mixed] [ref=e17]
  - 'button "Recover: Synthetic-Passw0rd!" [ref=e18]'
  - button "Contact billing@example.test" [ref=e19] [cursor=pointer]
  - button "Pay with card 4111 1111 1111 1111" [ref=e20]
  - 'button "Copy header Bearer synthetic.bearer.value" [pressed] [ref=e21]'
  - tablist [ref=e22]:
    - tab "Orders" [selected] [ref=e23]
    - tab "Invoices" [ref=e24]
  - table "Recent orders" [ref=e25]:
    - rowgroup [ref=e26]:
      - row "Order Buyer Total" [ref=e27]:
        - columnheader "Order" [ref=e28]
        - columnheader "Buyer" [ref=e29]
        - columnheader "Total" [ref=e30]
    - rowgroup [ref=e31]:
      - row "A-17 Nguyễn Thị Ánh 12.50" [ref=e32]:
        - cell "A-17" [ref=e33]
        - cell "Nguyễn Thị Ánh" [ref=e34]
        - cell "12.50" [ref=e35]
      - row "Quantity" [ref=e36]:
        - rowheader "Quantity" [ref=e37]:
          - spinbutton "Quantity" [ref=e38]: "3"
  - iframe [ref=e39]:
    - sectionfooter [ref=f1e1]:
      - button "Pay now" [ref=f1e2]
  - paragraph [ref=e40]: Card 4111 1111 1111 1111 was declined
```

# Test source

```ts
   6 | test('signs a member in', async ({ page }) => {
   7 |   await page.getByLabel('Password').fill('Synthetic-Passw0rd!');
>  8 |   await expect(page.getByText('Welcome back')).toBeVisible();
     |                                                ^ Error: expect(locator).toBeVisible() failed
   9 | });
```

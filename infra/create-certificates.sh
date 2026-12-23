#!/usr/bin/env bash
# Creates the two certificates that protect the identity provider's tokens and saves them in the
# Key Vault. They never stay on this computer. Usage: infra/create-certificates.sh <vault name>
set -euo pipefail
umask 077

vault=${1:?Give the name of the Key Vault}
folder=$(mktemp -d)
trap 'rm -rf "$folder"' EXIT

create() {
  local name=$1 usage=$2
  local count
  count=$(az keyvault secret list --vault-name "$vault" --query "length([?name=='$name'])" --output tsv)
  if [[ $count != 0 ]]; then
    echo "$name already exists, so it was left as it is: replacing it would sign everyone out."
    return
  fi

  openssl req -x509 -newkey rsa:3072 -sha256 -nodes -days 730 \
    -subj "/CN=Lunair Identity $name" -addext "keyUsage=critical,$usage" \
    -keyout "$folder/$name.key" -out "$folder/$name.crt" 2>/dev/null
  openssl pkcs12 -export -passout pass: \
    -inkey "$folder/$name.key" -in "$folder/$name.crt" -out "$folder/$name.pfx"
  openssl base64 -A -in "$folder/$name.pfx" -out "$folder/$name.txt"

  az keyvault secret set --vault-name "$vault" --name "$name" --file "$folder/$name.txt" --output none
  echo "$name created. It expires in two years."
}

create signing-certificate digitalSignature
create encryption-certificate keyEncipherment
